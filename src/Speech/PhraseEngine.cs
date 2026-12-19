using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BepInEx.Logging;
using Newtonsoft.Json.Linq;

namespace Overwatch.Speech
{
    internal sealed class PhraseEngine
    {
        readonly Dictionary<string,string[]> banks = new Dictionary<string,string[]>();
        readonly Dictionary<string,int> previous = new Dictionary<string,int>();
        readonly Random random = new Random();
        static readonly Regex Slot = new Regex(@"\{(?<key>[^{}]+)\}", RegexOptions.Compiled);
        public PhraseEngine(ManualLogSource log)
        {
            var assembly = typeof(PhraseEngine).Assembly;
            // Load a usable built-in set first. A malformed override cannot erase the defaults.
            string embedded = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(".phrases.json", StringComparison.Ordinal));
            if (embedded != null)
                using (var reader = new StreamReader(assembly.GetManifestResourceStream(embedded))) Load(reader.ReadToEnd(), log);
            string custom = Path.Combine(ContentPaths.PluginRoot, "phrases.json");
            if (File.Exists(custom))
                try { Load(File.ReadAllText(custom), log); }
                catch (IOException error) { log?.LogWarning("Cannot read phrase override: " + error.Message); }
            log?.LogInfo("OVERWATCH phrase families available: " + banks.Count);
        }
        void Load(string data, ManualLogSource log)
        {
            try { foreach (var entry in PhraseJson.Parse(data)) banks[entry.Key] = entry.Value; }
            catch (Exception error) when (error is Newtonsoft.Json.JsonException || error is InvalidDataException)
            { log?.LogWarning("Rejected invalid phrase document: " + error.Message); }
        }
        public string Render(string eventKey, IDictionary<string,string> slots)
        {
            if (eventKey == null || !banks.TryGetValue(eventKey, out string[] variants)) return "Radio message unavailable.";
            int chosen;
            lock (random)
            {
                int skip = previous.TryGetValue(eventKey, out int last) ? last : -1;
                chosen = random.Next(skip >= 0 && variants.Length > 1 ? variants.Length - 1 : variants.Length);
                if (skip >= 0 && variants.Length > 1 && chosen >= skip) ++chosen;
                previous[eventKey] = chosen;
            }
            string rendered = Slot.Replace(variants[chosen], match => slots != null && slots.TryGetValue(match.Groups["key"].Value, out string value) ? value ?? "" : "unknown");
            return Regex.Replace(rendered, @"\s+", " ").Trim();
        }
    }
    internal static class PhraseJson
    {
        public static Dictionary<string,string[]> Parse(string json)
        {
            var result = new Dictionary<string,string[]>(StringComparer.Ordinal);
            foreach (JProperty property in JObject.Parse(json).Properties())
            {
                if (!(property.Value is JArray list) || list.Count == 0 || list.Any(item => item.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)item)))
                    throw new InvalidDataException("Phrase family must contain nonempty strings: " + property.Name);
                result.Add(property.Name, list.Values<string>().ToArray());
            }
            return result;
        }
    }
}
