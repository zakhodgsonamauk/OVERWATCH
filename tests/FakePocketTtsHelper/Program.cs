using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

// Env switches: FAKE_READY_DELAY_MS (default 0), FAKE_NEVER_READY=1, FAKE_EXIT3_ONCE_FILE=<path> (first run: create file, exit 3),
// FAKE_PID_FILE=<path> (writes own pid), FAKE_EXIT_AFTER_MS.
internal static class Program
{
    private static int Main(string[] args)
    {
        int port = 0, parent = 0;
        for (int i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] == "--port") port = int.Parse(args[i + 1]);
            if (args[i] == "--parent-pid") parent = int.Parse(args[i + 1]);
        }
        string once = Environment.GetEnvironmentVariable("FAKE_EXIT3_ONCE_FILE");
        if (!string.IsNullOrEmpty(once) && !File.Exists(once)) { File.WriteAllText(once, "x"); return 3; }
        TcpListener listener;
        try { listener = new TcpListener(IPAddress.Loopback, port); listener.Start(); }
        catch (SocketException) { return 3; }
        int errLines; int.TryParse(Environment.GetEnvironmentVariable("FAKE_STDERR_LINES"), out errLines);
        for (int i = 0; i < errLines; i++) Console.Error.WriteLine("fake log line " + i);
        string pidFile = Environment.GetEnvironmentVariable("FAKE_PID_FILE");
        if (!string.IsNullOrEmpty(pidFile)) File.AppendAllText(pidFile, Process.GetCurrentProcess().Id + "\n");
        int delay; int.TryParse(Environment.GetEnvironmentVariable("FAKE_READY_DELAY_MS"), out delay);
        bool never = Environment.GetEnvironmentVariable("FAKE_NEVER_READY") == "1";
        DateTime readyAt = DateTime.UtcNow.AddMilliseconds(delay);
        if (parent > 0)
            new Thread(() =>
            {
                while (true)
                {
                    try { Process.GetProcessById(parent); } catch { Environment.Exit(0); }
                    Thread.Sleep(500);
                }
            }) { IsBackground = true }.Start();
        while (true)
        {
            using (TcpClient client = listener.AcceptTcpClient())
            {
                try
                {
                    var stream = client.GetStream();
                    var buf = new byte[4096];
                    int n = stream.Read(buf, 0, buf.Length);
                    string request = Encoding.ASCII.GetString(buf, 0, n);
                    string line = request.Split('\n')[0];
                    string body = "{}"; string status = "200 OK";
                    if (line.StartsWith("GET /health"))
                    {
                        bool ready = !never && DateTime.UtcNow >= readyAt;
                        body = "{\"ready\":" + (ready ? "true" : "false") + ",\"voices\":[\"alba\",\"marius\"],\"sample_rate\":24000,\"version\":\"fake\"}";
                    }
                    else if (line.StartsWith("POST /shutdown"))
                    {
                        Write(stream, status, "{}");
                        return 0;
                    }
                    else status = "404 Not Found";
                    Write(stream, status, body);
                }
                catch { }
            }
        }
    }

    private static void Write(Stream stream, string status, string body)
    {
        byte[] b = Encoding.UTF8.GetBytes(body);
        byte[] h = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: application/json\r\nContent-Length: " + b.Length + "\r\nConnection: close\r\n\r\n");
        stream.Write(h, 0, h.Length); stream.Write(b, 0, b.Length); stream.Flush();
    }
}
