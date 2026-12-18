// pockettts-helper: serves the OVERWATCH "917" PocketTTS helper protocol over
// the pockettts.cpp library (MIT, https://github.com/ServeurpersoCom/pockettts.cpp).
// Built inside the runner source tree by tools/fetch-pockettts.ps1 (see helper/build-helper.ps1).
//
//   pockettts-helper.exe --port <p> --parent-pid <pid> [--threads 2] [--model <gguf>] [--voices <gguf>]
//
// Listens on 127.0.0.1 only. Exit codes: 0 normal, 1 bad arguments or model failure, 3 port taken.
// Log goes to stderr only. No console window (GUI subsystem build).
#include "httplib.h"
#include "yyjson.h"
#include "ggml.h"
#include "gguf.h"
#include "pocket.h"

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <stdexcept>
#include <cstring>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#ifdef _WIN32
#    define WIN32_LEAN_AND_MEAN
#    include <windows.h>
#endif

static std::atomic<bool>        g_ready{ false };
static std::atomic<bool>        g_load_failed{ false };
static pt_context *             g_ctx = nullptr;
static std::string              g_voices_path, g_version;
static std::vector<std::string> g_voice_names;
static std::map<std::string, std::shared_ptr<pt_voice>> g_loaded;
static std::mutex               g_synth_mutex;  // one request at a time
static httplib::Server          g_srv;
static bool                     g_test_hooks = false;

static void logf_(const char * fmt, const char * a = "", const char * b = "") {
    fprintf(stderr, fmt, a, b);
    fputc('\n', stderr);
    fflush(stderr);
}

static std::string json_escape(const std::string & s) {
    std::string o;
    for (unsigned char c : s) {
        if (c == '"' || c == '\\') { o += '\\'; o += (char) c; }
        else if (c < 0x20) { char b[8]; snprintf(b, sizeof b, "\\u%04x", c); o += b; }
        else o += (char) c;
    }
    return o;
}

static void send_error(httplib::Response & res, int code, const std::string & msg) {
    res.status = code;
    res.set_content("{\"error\":\"" + json_escape(msg) + "\"}", "application/json");
}

static size_t utf8_len(const std::string & s) {
    size_t n = 0;
    for (unsigned char c : s) if ((c & 0xC0) != 0x80) n++;
    return n;
}

static std::vector<uint8_t> make_wav(const std::vector<float> & pcm, int rate) {
    const uint32_t bytes = (uint32_t) pcm.size() * 2;
    std::vector<uint8_t> w(44 + bytes);
    auto p32 = [&](size_t o, uint32_t v) { for (int i = 0; i < 4; i++) w[o + i] = (uint8_t) (v >> (8 * i)); };
    auto p16 = [&](size_t o, uint16_t v) { w[o] = (uint8_t) v; w[o + 1] = (uint8_t) (v >> 8); };
    memcpy(&w[0], "RIFF", 4); p32(4, 36 + bytes); memcpy(&w[8], "WAVEfmt ", 8);
    p32(16, 16); p16(20, 1); p16(22, 1); p32(24, (uint32_t) rate); p32(28, (uint32_t) rate * 2); p16(32, 2); p16(34, 16);
    memcpy(&w[36], "data", 4); p32(40, bytes);
    for (size_t i = 0; i < pcm.size(); i++) {
        float f = std::max(-1.0f, std::min(1.0f, pcm[i]));
        int16_t s = (int16_t) (f * 32767.0f);
        p16(44 + i * 2, (uint16_t) s);
    }
    return w;
}

static bool list_voices(const char * path) {
    struct gguf_init_params gp = { true, nullptr };
    struct gguf_context * g = gguf_init_from_file(path, gp);
    if (!g) return false;
    for (int64_t i = 0; i < gguf_get_n_tensors(g); i++) {
        std::string t = gguf_get_tensor_name(g, i);
        if (t.size() > 2 && t.compare(t.size() - 2, 2, ".k") == 0) g_voice_names.push_back(t.substr(0, t.size() - 2));
    }
    gguf_free(g);
    std::sort(g_voice_names.begin(), g_voice_names.end());
    return true;
}

static std::string health_json() {
    std::string j = std::string("{\"ready\":") + (g_ready ? "true" : "false") + ",\"voices\":[";
    for (size_t i = 0; i < g_voice_names.size(); i++) j += (i ? ",\"" : "\"") + json_escape(g_voice_names[i]) + "\"";
    j += "],\"sample_rate\":" + std::to_string(g_ready ? pt_sample_rate(g_ctx) : 24000) + ",\"version\":\"" +
         json_escape(g_version) + "\",\"speed_supported\":false}";
    return j;
}

static void handle_speak(const httplib::Request & req, httplib::Response & res) {
    if (!g_ready) { send_error(res, 503, "not ready"); return; }
    yyjson_doc * doc = yyjson_read(req.body.data(), req.body.size(), 0);
    if (!doc) { send_error(res, 400, "body is not valid JSON"); return; }
    yyjson_val * root = yyjson_doc_get_root(doc);
    const char * v = yyjson_get_str(yyjson_obj_get(root, "voice"));
    const char * t = yyjson_get_str(yyjson_obj_get(root, "text"));
    std::string voice = v ? v : "", text = t ? t : "";
    yyjson_doc_free(doc);  // speed is accepted and ignored: the runner has no speed control
    if (text.find_first_not_of(" \t\r\n") == std::string::npos) { send_error(res, 400, "empty text"); return; }
    if (utf8_len(text) > 600) { send_error(res, 400, "text over 600 chars"); return; }
    if (std::find(g_voice_names.begin(), g_voice_names.end(), voice) == g_voice_names.end()) {
        send_error(res, 400, "unknown voice '" + voice + "'");
        return;
    }
    std::lock_guard<std::mutex> lk(g_synth_mutex);
    try {
        if (g_test_hooks && text.find("[[fail]]") != std::string::npos) throw std::runtime_error("forced failure (test hook)");
        std::shared_ptr<pt_voice> pv;
        auto it = g_loaded.find(voice);
        if (it != g_loaded.end()) pv = it->second;
        else {
            pt_voice * raw = pt_voice_named(g_ctx, g_voices_path.c_str(), voice.c_str());
            if (!raw) throw std::runtime_error(std::string("voice load: ") + pt_last_error());
            pv = std::shared_ptr<pt_voice>(raw, pt_voice_free);
            g_loaded[voice] = pv;
        }
        std::vector<float> pcm;
        pt_tts_params p;
        pt_tts_default_params(&p);
        p.text = text.c_str();
        p.voice = pv.get();
        p.on_chunk = [](const float * s, int n, void * ud) -> bool {
            auto * out = (std::vector<float> *) ud;
            out->insert(out->end(), s, s + n);
            return true;
        };
        p.user_data = &pcm;
        int rc = pt_synthesize(g_ctx, &p, nullptr);
        if (rc != PT_STATUS_OK || pcm.empty()) throw std::runtime_error(rc != PT_STATUS_OK ? pt_last_error() : "no audio produced");
        auto wav = make_wav(pcm, pt_sample_rate(g_ctx));
        res.status = 200;
        res.set_content(std::string((const char *) wav.data(), wav.size()), "audio/wav");
    } catch (const std::exception & e) {
        logf_("[helper] synthesis failed: %s", e.what());
        send_error(res, 500, e.what());
    }
}

static void load_model(std::string model, std::string voices) {
    if (g_test_hooks && getenv("PTH_LOAD_DELAY_MS")) std::this_thread::sleep_for(std::chrono::milliseconds(atoi(getenv("PTH_LOAD_DELAY_MS"))));
    pt_init_params ip;
    pt_init_default_params(&ip);
    ip.model_path = model.c_str();
    ip.device = "CPU";
    g_ctx = pt_init(&ip);
    if (!g_ctx) { logf_("[helper] FATAL model load: %s", pt_last_error()); g_load_failed = true; _exit(1); }
    g_ready = true;
    logf_("[helper] ready");
}


// --filter-voices <in.gguf> <out.gguf> <name,name,...>: copies only the listed voices (tensors "<name>.*") into a new
// voices GGUF. Used by the fetch script to ship only the voices whose licence allows it. Prints the kept names.
static int filter_voices(const char * in, const char * out, const std::string & csv) {
    std::vector<std::string> keep;
    for (size_t p = 0; p <= csv.size();) {
        size_t q = csv.find(',', p); if (q == std::string::npos) q = csv.size();
        if (q > p) keep.push_back(csv.substr(p, q - p));
        p = q + 1;
    }
    struct ggml_context * data = nullptr;
    struct gguf_init_params gp = { false, &data };
    struct gguf_context * g = gguf_init_from_file(in, gp);
    if (!g) { fprintf(stderr, "cannot read %s\n", in); return 1; }
    struct gguf_context * o = gguf_init_empty();
    gguf_set_kv(o, g);  // keep the source metadata so the runner reads the same layout
    int kept = 0;
    for (int64_t i = 0; i < gguf_get_n_tensors(g); i++) {
        std::string t = gguf_get_tensor_name(g, i);
        size_t dot = t.find_last_of('.');
        std::string voice = dot == std::string::npos ? t : t.substr(0, dot);
        if (std::find(keep.begin(), keep.end(), voice) == keep.end()) continue;
        gguf_add_tensor(o, ggml_get_tensor(data, t.c_str()));
        kept++;
    }
    gguf_write_to_file(o, out, false);
    fprintf(stderr, "kept %d tensors\n", kept);
    gguf_free(o); gguf_free(g); ggml_free(data);
    return kept > 0 ? 0 : 1;
}

int main(int argc, char ** argv) {
    if (argc == 5 && !strcmp(argv[1], "--filter-voices")) return filter_voices(argv[2], argv[3], argv[4]);
    int port = 0, threads = 2;
    unsigned long parent = 0;
    std::string model, voices;
    std::string dir = ".";
    {
        std::string self = argv[0];
        size_t p = self.find_last_of("/\\");
        if (p != std::string::npos) dir = self.substr(0, p);
    }
    model = dir + "/model/pocket-tts-english_2026-09-Q4_K_M.gguf";
    voices = dir + "/voices/pocket-tts-english_2026-09-voices.gguf";
    for (int i = 1; i < argc; i++) {
        std::string a = argv[i];
        bool val = i + 1 < argc;
        if (a == "--port" && val) port = atoi(argv[++i]);
        else if (a == "--parent-pid" && val) parent = strtoul(argv[++i], nullptr, 10);
        else if (a == "--threads" && val) threads = std::max(1, atoi(argv[++i]));
        else if (a == "--model" && val) model = argv[++i];
        else if (a == "--voices" && val) voices = argv[++i];
        else { logf_("usage: pockettts-helper --port <p> --parent-pid <pid> [--threads N]"); return 1; }
    }
    if (port <= 0 || port > 65535) { logf_("usage: pockettts-helper --port <p> --parent-pid <pid> [--threads N]"); return 1; }
    g_test_hooks = getenv("PTH_TEST_HOOKS") != nullptr;
    // Thread cap: read by the runner's CPU backend setup (see helper/threads.patch).
#ifdef _WIN32
    _putenv_s("PT_CPU_THREADS", std::to_string(threads).c_str());  // CRT env: getenv in the runner reads this one
#else
    setenv("PT_CPU_THREADS", std::to_string(threads).c_str(), 1);
#endif
    g_voices_path = voices;
    g_version = std::string("pockettts.cpp ") + pt_version() + " english_2026-09 Q4_K_M";
    if (!list_voices(voices.c_str())) logf_("[helper] cannot read voices file %s", voices.c_str());

    g_srv.Get("/health", [](const httplib::Request &, httplib::Response & res) {
        res.set_content(health_json(), "application/json");
    });
    g_srv.Post("/speak", handle_speak);
    g_srv.Post("/shutdown", [](const httplib::Request &, httplib::Response & res) {
        res.set_content("{\"ok\":true}", "application/json");
        std::thread([] { std::this_thread::sleep_for(std::chrono::milliseconds(200)); fflush(stderr); _exit(0); }).detach();
    });
    g_srv.set_payload_max_length(64 * 1024);
    if (!g_srv.bind_to_port("127.0.0.1", port)) { logf_("[helper] port in use"); return 3; }

    if (parent) {
        std::thread([parent] {
#ifdef _WIN32
            HANDLE h = OpenProcess(SYNCHRONIZE, FALSE, (DWORD) parent);
            if (!h) { logf_("[helper] parent pid not found, exiting"); _exit(0); }
            WaitForSingleObject(h, INFINITE);
            logf_("[helper] parent gone, exiting");
            _exit(0);
#endif
        }).detach();
    }
    std::thread(load_model, model, voices).detach();
    logf_("[helper] listening on 127.0.0.1");
    g_srv.listen_after_bind();
    return 0;
}
