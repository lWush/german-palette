using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Text.RegularExpressions;

namespace GermanPalette
{
    // ==========================================
    // CONFIGURATION & DATA MODELS
    // ==========================================
    public class PaletteConfig
    {
        public string ApiKey { get; set; }
        public string Model { get; set; }
        public bool StartWithWindows { get; set; }

        public PaletteConfig()
        {
            ApiKey = "";
            Model = "gemini-3.5-flash-lite";
            StartWithWindows = true;
        }

        public static string GetConfigPath()
        {
            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GermanPalette");
            if (!Directory.Exists(appData)) Directory.CreateDirectory(appData);
            return Path.Combine(appData, "config.json");
        }

        public static PaletteConfig Load()
        {
            try
            {
                string path = GetConfigPath();
                if (File.Exists(path))
                {
                    var ser = new JavaScriptSerializer();
                    var dict = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                    var cfg = new PaletteConfig();
                    if (dict != null)
                    {
                        if (dict.ContainsKey("ApiKey")) cfg.ApiKey = Convert.ToString(dict["ApiKey"]);
                        if (dict.ContainsKey("Model")) cfg.Model = Convert.ToString(dict["Model"]);
                        if (dict.ContainsKey("StartWithWindows")) cfg.StartWithWindows = Convert.ToBoolean(dict["StartWithWindows"]);

                        // Auto-migrate degraded/deprecated legacy models to the fastest active Flash-Lite model
                        string mLow = (cfg.Model ?? "").Trim().ToLowerInvariant();
                        if (string.IsNullOrEmpty(mLow) ||
                            mLow == "gemini-3.1-flash-lite" ||
                            mLow == "gemini-2.5-flash-lite" ||
                            mLow == "gemini-2.0-flash-lite" ||
                            mLow.StartsWith("gemma-4-"))
                        {
                            cfg.Model = "gemini-3.5-flash-lite";
                            cfg.Save();
                        }
                        return cfg;
                    }
                }
            }
            catch { }

            var fallback = new PaletteConfig();
            try
            {
                string localDocState = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "..", "Grammar Practice", "data", "user-state.json");
                if (File.Exists(localDocState))
                {
                    string raw = File.ReadAllText(localDocState, Encoding.UTF8);
                    int idx = raw.IndexOf("\"geminiApiKey\":");
                    if (idx > -1)
                    {
                        int q1 = raw.IndexOf("\"", idx + 15);
                        int q2 = raw.IndexOf("\"", q1 + 1);
                        if (q1 > -1 && q2 > q1) fallback.ApiKey = raw.Substring(q1 + 1, q2 - q1 - 1);
                    }
                }
            }
            catch { }

            fallback.Save();
            return fallback;
        }

        public void Save()
        {
            try
            {
                var ser = new JavaScriptSerializer();
                File.WriteAllText(GetConfigPath(), ser.Serialize(this), Encoding.UTF8);
            }
            catch { }
        }
    }

    public class TranslationResult
    {
        public string Id { get; set; }
        public string Timestamp { get; set; }
        public string Input { get; set; }
        public string DetectedLanguage { get; set; }
        public string Translation { get; set; }
        public string Article { get; set; }
        public string Gender { get; set; }
        public string Plural { get; set; }
        public string PartOfSpeech { get; set; }
        public string VerbForms { get; set; }
        public string Governance { get; set; }
        public string Alternatives { get; set; }
        public string GrammarTip { get; set; }
        public string Example { get; set; }
        public string ExampleTranslation { get; set; }
        public string Example2 { get; set; }
        public string Example2Translation { get; set; }
        public string ModelUsed { get; set; }

        public TranslationResult()
        {
            Id = Guid.NewGuid().ToString("N");
            Timestamp = DateTime.UtcNow.ToString("o");
            DetectedLanguage = "";
            Translation = "";
            Article = "";
            Gender = "";
            Plural = "";
            PartOfSpeech = "";
            VerbForms = "";
            Governance = "";
            Alternatives = "";
            GrammarTip = "";
            Example = "";
            ExampleTranslation = "";
            Example2 = "";
            Example2Translation = "";
            ModelUsed = "";
        }
    }

    // ==========================================
    // LOCAL HISTORY RECORDER
    // ==========================================
    public class LocalHistoryManager
    {
        private static readonly object FileLock = new object();

        public static string GetHistoryFilePath()
        {
            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GermanPalette");
            if (!Directory.Exists(appData)) Directory.CreateDirectory(appData);
            return Path.Combine(appData, "history.jsonl");
        }

        public static void Append(TranslationResult res)
        {
            if (res == null) return;
            Task.Factory.StartNew(() =>
            {
                lock (FileLock)
                {
                    try
                    {
                        var ser = new JavaScriptSerializer();
                        string line = ser.Serialize(res) + Environment.NewLine;
                        File.AppendAllText(GetHistoryFilePath(), line, Encoding.UTF8);

                        // Also mirror to project folder
                        string localDocPath = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "history.jsonl");
                        File.AppendAllText(localDocPath, line, Encoding.UTF8);
                    }
                    catch { }
                }
            });
        }

        public static List<TranslationResult> GetRecentTranslations(int maxCount = 20)
        {
            var list = new List<TranslationResult>();
            try
            {
                string path = GetHistoryFilePath();
                if (!File.Exists(path)) return list;

                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                var ser = new JavaScriptSerializer();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (int i = lines.Length - 1; i >= 0 && list.Count < maxCount; i--)
                {
                    string line = lines[i].Trim();
                    if (string.IsNullOrEmpty(line)) continue;
                    try
                    {
                        var res = ser.Deserialize<TranslationResult>(line);
                        if (res != null && !string.IsNullOrEmpty(res.Input))
                        {
                            string key = res.Input.Trim().ToLowerInvariant();
                            if (!seen.Contains(key))
                            {
                                seen.Add(key);
                                list.Add(res);
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return list;
        }
    }

    // ==========================================
    // PROOFING DATA MODELS & SEPARATE HISTORY
    // ==========================================
    public class ProofingCorrection
    {
        public string Original { get; set; }
        public string Corrected { get; set; }
        public string Rule { get; set; }
        public string Explanation { get; set; }
    }

    public class ProofingResult
    {
        public string Id { get; set; }
        public string Timestamp { get; set; }
        public string Input { get; set; }
        public bool IsCorrect { get; set; }
        public string CorrectedText { get; set; }
        public string EnglishTranslation { get; set; }
        public string CefrLevel { get; set; }
        public List<ProofingCorrection> Corrections { get; set; }
        public string Advice { get; set; }
        public string NaturalAlternative { get; set; }
        public string ModelUsed { get; set; }

        public ProofingResult()
        {
            Id = Guid.NewGuid().ToString("N");
            Timestamp = DateTime.UtcNow.ToString("o");
            Input = "";
            IsCorrect = false;
            CorrectedText = "";
            EnglishTranslation = "";
            CefrLevel = "";
            Corrections = new List<ProofingCorrection>();
            Advice = "";
            NaturalAlternative = "";
            ModelUsed = "";
        }
    }

    public class ProofingHistoryManager
    {
        private static readonly object FileLock = new object();

        public static string GetHistoryFilePath()
        {
            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GermanPalette");
            if (!Directory.Exists(appData)) Directory.CreateDirectory(appData);
            return Path.Combine(appData, "proofing_history.jsonl");
        }

        public static void Append(ProofingResult res)
        {
            if (res == null) return;
            Task.Factory.StartNew(() =>
            {
                lock (FileLock)
                {
                    try
                    {
                        var ser = new JavaScriptSerializer();
                        string line = ser.Serialize(res) + Environment.NewLine;
                        File.AppendAllText(GetHistoryFilePath(), line, Encoding.UTF8);

                        // Also mirror to executable folder
                        string localDocPath = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "proofing_history.jsonl");
                        File.AppendAllText(localDocPath, line, Encoding.UTF8);
                    }
                    catch { }
                }
            });
        }

        public static List<ProofingResult> GetRecentProofings(int maxCount = 20)
        {
            var list = new List<ProofingResult>();
            try
            {
                string path = GetHistoryFilePath();
                if (!File.Exists(path)) return list;

                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                var ser = new JavaScriptSerializer();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (int i = lines.Length - 1; i >= 0 && list.Count < maxCount; i--)
                {
                    string line = lines[i].Trim();
                    if (string.IsNullOrEmpty(line)) continue;
                    try
                    {
                        var res = ser.Deserialize<ProofingResult>(line);
                        if (res != null && !string.IsNullOrEmpty(res.Input))
                        {
                            string key = res.Input.Trim().ToLowerInvariant();
                            if (!seen.Contains(key))
                            {
                                seen.Add(key);
                                list.Add(res);
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return list;
        }
    }

    // ==========================================
    // FUTURE-PROOF DYNAMIC MODEL REGISTRY & CAPABILITY CACHE
    // ==========================================
    public static class GeminiModelRegistry
    {
        private static readonly string[] SeedFastModels = new[]
        {
            "gemini-3.5-flash-lite",
            "gemini-flash-lite-latest",
            "gemini-3.6-flash"
        };

        private static readonly object RegLock = new object();
        private static List<string> discoveredModels = new List<string>(SeedFastModels);
        private static List<string> rankedPool = new List<string>(SeedFastModels);
        // 0 = thinkingLevel:"minimal", 1 = thinkingBudget:0, 2 = omit thinkingConfig
        private static readonly Dictionary<string, int> ModelThinkingMode =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static bool discoveryStarted = false;

        static GeminiModelRegistry()
        {
            // Known models that reject thinkingLevel: minimal
            ModelThinkingMode["gemini-3.7-flash"] = 2;
            ModelThinkingMode["gemini-3.8-flash"] = 2;
            ModelThinkingMode["gemini-flash-latest"] = 2;
        }

        public static List<string> GetKnownAndDiscoveredModels()
        {
            lock (RegLock)
            {
                return new List<string>(discoveredModels);
            }
        }

        public static List<string> GetOrderedModels(string preferredModel)
        {
            var list = new List<string>();
            if (!string.IsNullOrWhiteSpace(preferredModel))
            {
                list.Add(preferredModel.Trim());
            }
            lock (RegLock)
            {
                foreach (var m in rankedPool)
                {
                    if (!list.Contains(m)) list.Add(m);
                }
                foreach (var m in SeedFastModels)
                {
                    if (!list.Contains(m)) list.Add(m);
                }
            }
            return list;
        }

        public static int GetThinkingMode(string model)
        {
            if (string.IsNullOrEmpty(model)) return 0;
            lock (RegLock)
            {
                int mode;
                if (ModelThinkingMode.TryGetValue(model, out mode)) return mode;
                string low = model.ToLowerInvariant();
                if (low.StartsWith("gemma")) return 2;
                return 0;
            }
        }

        public static bool TryDowngradeThinkingMode(string model, string errorBody)
        {
            if (string.IsNullOrEmpty(model) || string.IsNullOrEmpty(errorBody)) return false;
            string low = errorBody.ToLowerInvariant();
            if (!low.Contains("thinking")) return false;

            lock (RegLock)
            {
                int curr = 0;
                ModelThinkingMode.TryGetValue(model, out curr);
                if (curr < 2)
                {
                    ModelThinkingMode[model] = (curr == 0) ? 2 : 2;
                    return true;
                }
            }
            return false;
        }

        public static object BuildGenerationConfig(string model, double temperature, bool jsonMime, int maxOutputTokens)
        {
            int tMode = GetThinkingMode(model);
            var cfg = new Dictionary<string, object>();
            cfg["temperature"] = temperature;
            if (maxOutputTokens > 0) cfg["maxOutputTokens"] = maxOutputTokens;
            if (jsonMime && !model.ToLowerInvariant().StartsWith("gemma"))
            {
                cfg["responseMimeType"] = "application/json";
            }
            if (tMode == 0)
            {
                cfg["thinkingConfig"] = new Dictionary<string, object> { { "thinkingLevel", "minimal" } };
            }
            else if (tMode == 1)
            {
                cfg["thinkingConfig"] = new Dictionary<string, object> { { "thinkingBudget", 0 } };
            }
            return cfg;
        }

        public static object BuildPayload(string model, string systemInstruction, string userText, double temperature, bool jsonMime, int maxOutputTokens)
        {
            var payload = new Dictionary<string, object>();
            if (!string.IsNullOrEmpty(systemInstruction))
            {
                if (model.ToLowerInvariant().StartsWith("gemma"))
                {
                    userText = systemInstruction + "\n\n" + userText;
                }
                else
                {
                    payload["systemInstruction"] = new
                    {
                        parts = new[] { new { text = systemInstruction } }
                    };
                }
            }
            payload["contents"] = new[]
            {
                new { role = "user", parts = new[] { new { text = userText } } }
            };
            payload["generationConfig"] = BuildGenerationConfig(model, temperature, jsonMime, maxOutputTokens);
            return payload;
        }

        public static void RefreshModelsAsync(string apiKey)
        {
            if (string.IsNullOrWhiteSpace(apiKey)) return;
            lock (RegLock)
            {
                if (discoveryStarted) return;
                discoveryStarted = true;
            }
            Task.Factory.StartNew(() =>
            {
                try { DiscoverFastModelsSync(apiKey); } catch { }
            });
        }

        public static List<string> DiscoverFastModelsSync(string apiKey)
        {
            var found = new List<string>(SeedFastModels);
            if (string.IsNullOrWhiteSpace(apiKey)) return found;

            try
            {
                string url = string.Format("https://generativelanguage.googleapis.com/v1beta/models?key={0}&pageSize=100", apiKey);
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Proxy = null;
                req.KeepAlive = true;
                req.Timeout = 5000;

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string raw = sr.ReadToEnd();
                    var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                    var obj = ser.Deserialize<Dictionary<string, object>>(raw);
                    if (obj != null && obj.ContainsKey("models"))
                    {
                        var arr = obj["models"] as System.Collections.ArrayList;
                        if (arr != null)
                        {
                            var extras = new List<string>();
                            foreach (var item in arr)
                            {
                                var m = item as Dictionary<string, object>;
                                if (m == null || !m.ContainsKey("name")) continue;
                                string name = Convert.ToString(m["name"]).Replace("models/", "").Trim();
                                string low = name.ToLowerInvariant();

                                // Must support generateContent
                                bool supportsGen = false;
                                if (m.ContainsKey("supportedGenerationMethods"))
                                {
                                    var meths = m["supportedGenerationMethods"] as System.Collections.ArrayList;
                                    if (meths != null)
                                    {
                                        foreach (var me in meths)
                                        {
                                            if (string.Equals(Convert.ToString(me), "generateContent", StringComparison.OrdinalIgnoreCase))
                                            {
                                                supportsGen = true;
                                                break;
                                            }
                                        }
                                    }
                                }
                                if (!supportsGen) continue;

                                // Filter to fast text flash/lite models (exclude tts, image, audio, omni, deprecated 2.x, degraded 3.1-lite)
                                if (!(low.Contains("flash") || low.Contains("lite"))) continue;
                                if (low.Contains("tts") || low.Contains("image") || low.Contains("audio") || low.Contains("omni") || low.Contains("live")) continue;
                                if (low.Contains("2.0") || low.Contains("2.5") || low.Contains("1.5") || low.Contains("3.1-flash-lite")) continue;

                                if (!found.Contains(name) && !extras.Contains(name))
                                {
                                    extras.Add(name);
                                }
                            }

                            // Prioritize newer flash-lite models first, then other flash models
                            extras.Sort((a, b) =>
                            {
                                bool aLite = a.ToLowerInvariant().Contains("lite");
                                bool bLite = b.ToLowerInvariant().Contains("lite");
                                if (aLite != bLite) return aLite ? -1 : 1;
                                return string.Compare(b, a, StringComparison.OrdinalIgnoreCase);
                            });

                            foreach (var e in extras) found.Add(e);
                        }
                    }
                }
            }
            catch { }

            lock (RegLock)
            {
                discoveredModels = new List<string>(found);
            }
            return found;
        }

        public static string BenchmarkFastestModel(string apiKey, out List<string> allModels, out string statusMessage)
        {
            allModels = DiscoverFastModelsSync(apiKey);
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                statusMessage = "Enter an API key first.";
                return "gemini-3.5-flash-lite";
            }

            // Benchmark up to top 8 flash-lite/flash candidates in parallel
            var candidates = new List<string>();
            foreach (var m in allModels)
            {
                if (candidates.Count >= 8) break;
                candidates.Add(m);
            }

            var results = new List<KeyValuePair<string, long>>();
            var resLock = new object();
            var tasks = new List<Task>();

            foreach (var cand in candidates)
            {
                string modelName = cand;
                tasks.Add(Task.Factory.StartNew(() =>
                {
                    long ms = PingModelLatencyMs(modelName, apiKey);
                    if (ms > 0)
                    {
                        lock (resLock)
                        {
                            results.Add(new KeyValuePair<string, long>(modelName, ms));
                        }
                    }
                }));
            }

            Task.WaitAll(tasks.ToArray(), 5500);

            if (results.Count > 0)
            {
                results.Sort((a, b) => a.Value.CompareTo(b.Value));
                lock (RegLock)
                {
                    rankedPool = new List<string>();
                    foreach (var kv in results) rankedPool.Add(kv.Key);
                    foreach (var s in SeedFastModels)
                    {
                        if (!rankedPool.Contains(s)) rankedPool.Add(s);
                    }
                }
                string winner = results[0].Key;
                long winnerMs = results[0].Value;
                statusMessage = string.Format("✓ Fastest: {0} ({1}ms) · {2} active models found", winner, winnerMs, results.Count);
                return winner;
            }

            statusMessage = "Probe failed — using gemini-3.5-flash-lite";
            return "gemini-3.5-flash-lite";
        }

        private static long PingModelLatencyMs(string model, string apiKey)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    string url = string.Format("https://generativelanguage.googleapis.com/v1beta/models/{0}:generateContent?key={1}", model, apiKey);
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.Method = "POST";
                    req.ContentType = "application/json";
                    req.Proxy = null;
                    req.KeepAlive = true;
                    req.Timeout = 4500;
                    req.ReadWriteTimeout = 4500;

                    var payload = BuildPayload(model, null, "Reply OK", 0.0, false, 4);
                    var ser = new JavaScriptSerializer();
                    byte[] bytes = Encoding.UTF8.GetBytes(ser.Serialize(payload));
                    using (var st = req.GetRequestStream()) st.Write(bytes, 0, bytes.Length);
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        sr.ReadToEnd();
                        sw.Stop();
                        if (resp.StatusCode == HttpStatusCode.OK) return sw.ElapsedMilliseconds;
                    }
                }
                catch (WebException wex)
                {
                    var errResp = wex.Response as HttpWebResponse;
                    if (errResp != null && (int)errResp.StatusCode == 400)
                    {
                        string errBody = "";
                        try
                        {
                            using (var er = new StreamReader(errResp.GetResponseStream(), Encoding.UTF8)) errBody = er.ReadToEnd();
                        }
                        catch { }
                        if (TryDowngradeThinkingMode(model, errBody)) continue;
                    }
                    return -1;
                }
                catch
                {
                    return -1;
                }
            }
            return -1;
        }
    }

    // ==========================================
    // SQLITE ZERO-RAM LOCAL DICTIONARY (TIER 0: < 0.5ms)
    // ==========================================
    public class SqliteDictionary
    {
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_open16", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open16([MarshalAs(UnmanagedType.LPWStr)] string filename, out IntPtr db);

        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_prepare16_v2", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_prepare16_v2(IntPtr db, [MarshalAs(UnmanagedType.LPWStr)] string zSql, int nByte, out IntPtr ppStmt, IntPtr pzTail);

        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_bind_text16", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_bind_text16(IntPtr stmt, int index, [MarshalAs(UnmanagedType.LPWStr)] string val, int nByte, IntPtr destructor);

        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_step(IntPtr stmt);

        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_text16", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_text16(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_reset", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_reset(IntPtr stmt);

        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_clear_bindings", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_clear_bindings(IntPtr stmt);

        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_finalize(IntPtr stmt);

        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_close", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close(IntPtr db);

        private const int SQLITE_ROW = 100;
        private const int SQLITE_OK = 0;

        private static IntPtr db = IntPtr.Zero;
        private static IntPtr stmt = IntPtr.Zero;
        private static readonly object dbLock = new object();
        public static bool IsAvailable { get; private set; }

        public static void Initialize()
        {
            lock (dbLock)
            {
                if (IsAvailable) return;
                try
                {
                    string dbPath = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "offline_dictionary.db");
                    if (!File.Exists(dbPath))
                    {
                        string asmDir = Path.GetDirectoryName(typeof(SqliteDictionary).Assembly.Location);
                        if (!string.IsNullOrEmpty(asmDir)) dbPath = Path.Combine(asmDir, "offline_dictionary.db");
                    }
                    if (!File.Exists(dbPath)) return;

                    int rc = sqlite3_open16(dbPath, out db);
                    if (rc == SQLITE_OK)
                    {
                        string sql = "SELECT lang, trans, art, gender, plural, pos FROM words WHERE query = ? LIMIT 1;";
                        rc = sqlite3_prepare16_v2(db, sql, -1, out stmt, IntPtr.Zero);
                        if (rc == SQLITE_OK)
                        {
                            IsAvailable = true;
                        }
                    }
                }
                catch { }
            }
        }

        public static string ArticleFromGender(string gender)
        {
            if (string.IsNullOrEmpty(gender)) return "";
            string g = gender.ToLowerInvariant();
            if (g.Contains("masc") || g.Contains("mask")) return "der";
            if (g.Contains("fem")) return "die";
            if (g.Contains("neut")) return "das";
            return "";
        }

        private static TranslationResult RawQuery(string exactKey, string originalInput)
        {
            if (string.IsNullOrWhiteSpace(exactKey)) return null;
            if (!IsAvailable) Initialize();
            if (!IsAvailable) return null;

            lock (dbLock)
            {
                try
                {
                    sqlite3_reset(stmt);
                    sqlite3_clear_bindings(stmt);
                    sqlite3_bind_text16(stmt, 1, exactKey, -1, IntPtr.Zero);

                    if (sqlite3_step(stmt) == SQLITE_ROW)
                    {
                        string lang = Marshal.PtrToStringUni(sqlite3_column_text16(stmt, 0)) ?? "";
                        string trans = Marshal.PtrToStringUni(sqlite3_column_text16(stmt, 1)) ?? "";
                        string art = Marshal.PtrToStringUni(sqlite3_column_text16(stmt, 2)) ?? "";
                        string gender = Marshal.PtrToStringUni(sqlite3_column_text16(stmt, 3)) ?? "";
                        string plural = Marshal.PtrToStringUni(sqlite3_column_text16(stmt, 4)) ?? "";
                        string pos = Marshal.PtrToStringUni(sqlite3_column_text16(stmt, 5)) ?? "";

                        if (lang == "en" && string.IsNullOrEmpty(art) && !string.IsNullOrEmpty(gender))
                        {
                            art = ArticleFromGender(gender);
                        }
                        if (lang == "de")
                        {
                            art = ""; // Don't prepend German article to English translation; Gender badge still displays!
                        }

                        return new TranslationResult
                        {
                            Input = originalInput,
                            DetectedLanguage = lang,
                            Translation = trans,
                            Article = art,
                            Gender = gender,
                            Plural = plural,
                            PartOfSpeech = pos,
                            ModelUsed = "offline-dictionary"
                        };
                    }
                }
                catch { }
                return null;
            }
        }

        public static TranslationResult Lookup(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            string cleaned = input.Trim().Trim('.', ',', '!', '?', ';', ':', '"', '\'');
            if (string.IsNullOrEmpty(cleaned)) return null;

            string key = cleaned.ToLowerInvariant();
            string stripped = key;
            string[] prefixes = new[] { "der ", "die ", "das ", "ein ", "eine ", "einen ", "einem ", "einer ", "the ", "a ", "an ", "to " };
            foreach (var p in prefixes)
            {
                if (stripped.StartsWith(p))
                {
                    stripped = stripped.Substring(p.Length).Trim();
                    break;
                }
            }

            // Only perform single-word / article+word dictionary lookup
            if (stripped.Contains(" ")) return null;

            TranslationResult res = RawQuery(key, input.Trim());
            if (res == null && stripped != key)
            {
                res = RawQuery(stripped, input.Trim());
            }

            // Quality guard: skip noisy English idiom collisions (e.g. "dog" -> "jdm. auf den Fersen sein")
            // so Tier 1 NMT + reverse gender lookup handles them accurately in ~40ms!
            if (res != null && res.DetectedLanguage == "en")
            {
                string t = (res.Translation ?? "").Trim();
                if (t.Contains("jdm.") || t.Contains("etw.") || t.Contains("jdn.") || t.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length > 2)
                {
                    return null;
                }
            }

            return res;
        }

        // Fast 0.1ms German noun metadata lookup (used to attach gender/article/plural to NMT & streamed words!)
        public static TranslationResult LookupGermanMeta(string germanWord)
        {
            if (string.IsNullOrWhiteSpace(germanWord)) return null;
            string cleaned = germanWord.Trim().Trim('.', ',', '!', '?', ';', ':', '"', '\'').ToLowerInvariant();
            string[] prefixes = new[] { "der ", "die ", "das ", "ein ", "eine ", "einen ", "einem ", "einer ", "den ", "dem ", "des " };
            foreach (var p in prefixes)
            {
                if (cleaned.StartsWith(p))
                {
                    cleaned = cleaned.Substring(p.Length).Trim();
                    break;
                }
            }
            if (string.IsNullOrEmpty(cleaned) || cleaned.Contains(" ")) return null;

            var meta = RawQuery(cleaned, germanWord.Trim());
            if (meta != null && meta.DetectedLanguage == "de" && !string.IsNullOrEmpty(meta.Gender))
            {
                meta.Article = ArticleFromGender(meta.Gender);
                return meta;
            }
            return null;
        }
    }

    // ==========================================
    // TIER 1: INSTANT WARM NMT ENGINE (35 - 80ms) + SPECULATIVE CACHE
    // ==========================================
    public static class FastNmtTranslator
    {
        private static readonly Dictionary<string, TranslationResult> SpeculativeCache =
            new Dictionary<string, TranslationResult>(StringComparer.OrdinalIgnoreCase);
        private static readonly Queue<string> CacheOrder = new Queue<string>();
        private static readonly object SpecLock = new object();
        private static DateTime lastNmtPrewarm = DateTime.MinValue;

        private static readonly HashSet<string> GermanHints = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ich", "du", "er", "sie", "es", "wir", "ihr", "ist", "bin", "sind", "war", "waren",
            "habe", "hast", "hat", "haben", "habt", "nicht", "kein", "keine", "keinen",
            "und", "oder", "aber", "doch", "weil", "dass", "wenn", "obwohl", "denn",
            "der", "die", "das", "den", "dem", "des", "ein", "eine", "einen", "einem", "einer",
            "mit", "auf", "für", "von", "zu", "zum", "zur", "bei", "aus", "nach", "seit", "wegen",
            "über", "unter", "durch", "gegen", "ohne", "zwischen", "neben", "hinter", "vor",
            "wie", "was", "wo", "wann", "warum", "wer", "welcher", "welche", "welches",
            "kann", "kannst", "können", "muss", "müssen", "will", "wollen", "soll", "sollen",
            "wird", "werden", "wurde", "würde", "heute", "gestern", "morgen", "jetzt", "schon",
            "noch", "auch", "sehr", "immer", "hier", "dort", "bitte", "danke", "hallo", "guten",
            "mich", "dich", "sich", "uns", "euch", "mir", "dir", "ihm", "ihnen", "mein", "dein", "sein"
        };

        public static void Prewarm()
        {
            if ((DateTime.UtcNow - lastNmtPrewarm).TotalSeconds < 25) return;
            lastNmtPrewarm = DateTime.UtcNow;

            Task.Factory.StartNew(() =>
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create("https://translate.googleapis.com/generate_204");
                    req.Method = "GET";
                    req.Proxy = null;
                    req.KeepAlive = true;
                    req.Timeout = 2500;
                    using (var resp = req.GetResponse()) { }
                }
                catch { }
            });
        }

        public static TranslationResult GetSpeculative(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            lock (SpecLock)
            {
                TranslationResult r;
                if (SpeculativeCache.TryGetValue(input.Trim(), out r)) return r;
            }
            return null;
        }

        private static void StoreSpeculative(string key, TranslationResult res)
        {
            if (string.IsNullOrWhiteSpace(key) || res == null) return;
            lock (SpecLock)
            {
                if (!SpeculativeCache.ContainsKey(key))
                {
                    CacheOrder.Enqueue(key);
                    while (CacheOrder.Count > 80)
                    {
                        string oldest = CacheOrder.Dequeue();
                        SpeculativeCache.Remove(oldest);
                    }
                }
                SpeculativeCache[key] = res;
            }
        }

        private static bool LooksGerman(string text)
        {
            foreach (char c in text)
            {
                if (c == 'ä' || c == 'ö' || c == 'ü' || c == 'ß' || c == 'Ä' || c == 'Ö' || c == 'Ü')
                    return true;
            }

            string[] tokens = text.Split(new[] { ' ', '\t', '\r', '\n', ',', '.', '!', '?', ';', ':', '"', '\'' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 1)
            {
                var meta = SqliteDictionary.LookupGermanMeta(tokens[0]);
                if (meta != null) return true;
                if (GermanHints.Contains(tokens[0])) return true;
                return false;
            }

            int deHits = 0;
            foreach (var tok in tokens)
            {
                if (GermanHints.Contains(tok)) deHits++;
            }
            return deHits >= 2 || (tokens.Length <= 3 && deHits >= 1);
        }

        public static TranslationResult TranslateFast(string input, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            string cleanInput = input.Trim();

            var cached = GetSpeculative(cleanInput);
            if (cached != null) return cached;

            if (ct.IsCancellationRequested) return null;

            bool guessDe = LooksGerman(cleanInput);
            string targetLang = guessDe ? "en" : "de";

            string detectedSl;
            string translated = QueryGtx(cleanInput, targetLang, ct, out detectedSl);
            if (string.IsNullOrWhiteSpace(translated) || ct.IsCancellationRequested) return null;

            // If we guessed English->German, but Google detected German (or returned identical text), flip to German->English!
            if (targetLang == "de" && string.Equals(detectedSl, "de", StringComparison.OrdinalIgnoreCase))
            {
                string flipped = QueryGtx(cleanInput, "en", ct, out detectedSl);
                if (!string.IsNullOrWhiteSpace(flipped))
                {
                    translated = flipped;
                    targetLang = "en";
                    detectedSl = "de";
                }
            }
            else if (targetLang == "en" && string.Equals(detectedSl, "en", StringComparison.OrdinalIgnoreCase))
            {
                string flipped = QueryGtx(cleanInput, "de", ct, out detectedSl);
                if (!string.IsNullOrWhiteSpace(flipped))
                {
                    translated = flipped;
                    targetLang = "de";
                    detectedSl = "en";
                }
            }

            var res = new TranslationResult
            {
                Input = cleanInput,
                DetectedLanguage = (targetLang == "en") ? "de" : "en",
                Translation = translated.Trim(),
                ModelUsed = "fast-nmt"
            };

            // Determine if single-word / short noun term so we ALWAYS show gender!
            string strippedInput = cleanInput.Trim('.', ',', '!', '?', ';', ':', '"', '\'');
            string[] inWords = strippedInput.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            bool isSingleTerm = (inWords.Length == 1) ||
                (inWords.Length == 2 && (
                    inWords[0].Equals("the", StringComparison.OrdinalIgnoreCase) ||
                    inWords[0].Equals("a", StringComparison.OrdinalIgnoreCase) ||
                    inWords[0].Equals("an", StringComparison.OrdinalIgnoreCase) ||
                    inWords[0].Equals("to", StringComparison.OrdinalIgnoreCase) ||
                    inWords[0].Equals("der", StringComparison.OrdinalIgnoreCase) ||
                    inWords[0].Equals("die", StringComparison.OrdinalIgnoreCase) ||
                    inWords[0].Equals("das", StringComparison.OrdinalIgnoreCase) ||
                    inWords[0].Equals("ein", StringComparison.OrdinalIgnoreCase) ||
                    inWords[0].Equals("eine", StringComparison.OrdinalIgnoreCase)));

            if (isSingleTerm)
            {
                if (res.DetectedLanguage == "en")
                {
                    // Reverse-lookup the German translation in SQLite (0.1ms) to immediately get der/die/das + gender + plural!
                    var meta = SqliteDictionary.LookupGermanMeta(res.Translation);
                    if (meta != null)
                    {
                        res.Article = meta.Article;
                        res.Gender = meta.Gender;
                        res.Plural = meta.Plural;
                        res.PartOfSpeech = meta.PartOfSpeech;
                    }
                }
                else
                {
                    // DE -> EN: lookup the German input word in SQLite (0.1ms) to immediately show its gender badge & plural!
                    var meta = SqliteDictionary.LookupGermanMeta(strippedInput);
                    if (meta != null)
                    {
                        res.Article = "";
                        res.Gender = meta.Gender;
                        res.Plural = meta.Plural;
                        res.PartOfSpeech = meta.PartOfSpeech;
                    }
                }
            }
            else
            {
                res.PartOfSpeech = "sentence";
            }

            StoreSpeculative(cleanInput, res);
            return res;
        }

        private static string QueryGtx(string text, string tl, CancellationToken ct, out string detectedSl)
        {
            detectedSl = "";
            HttpWebRequest req = null;
            CancellationTokenRegistration reg = default(CancellationTokenRegistration);
            try
            {
                string url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=" + tl + "&dt=t&q=" + Uri.EscapeDataString(text);
                req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.UserAgent = "Mozilla/5.0";
                req.Proxy = null;
                req.KeepAlive = true;
                req.Timeout = 1800;
                req.ReadWriteTimeout = 1800;

                if (ct.CanBeCanceled)
                {
                    HttpWebRequest reqRef = req;
                    reg = ct.Register(() => { try { reqRef.Abort(); } catch { } });
                }

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string raw = sr.ReadToEnd();
                    var ser = new JavaScriptSerializer();
                    var outer = ser.Deserialize<System.Collections.ArrayList>(raw);
                    if (outer != null && outer.Count > 0)
                    {
                        if (outer.Count > 2 && outer[2] != null)
                        {
                            detectedSl = Convert.ToString(outer[2]);
                        }
                        var segs = outer[0] as System.Collections.ArrayList;
                        if (segs != null)
                        {
                            var sb = new StringBuilder();
                            foreach (var s in segs)
                            {
                                var pair = s as System.Collections.ArrayList;
                                if (pair != null && pair.Count > 0 && pair[0] != null)
                                {
                                    sb.Append(Convert.ToString(pair[0]));
                                }
                            }
                            return sb.ToString().Trim();
                        }
                    }
                }
            }
            catch { }
            finally
            {
                try { reg.Dispose(); } catch { }
            }
            return null;
        }
    }

    // ==========================================
    // GEMINI STREAMING PROOFREADING ENGINE (650ms HEDGED RACE)
    // ==========================================
    public class GeminiProofreader
    {
        private static readonly Dictionary<string, ProofingResult> MemoryCache =
            new Dictionary<string, ProofingResult>(StringComparer.OrdinalIgnoreCase);
        private static readonly object CacheLock = new object();

        public static void WarmCache()
        {
            Task.Factory.StartNew(() =>
            {
                try
                {
                    var history = ProofingHistoryManager.GetRecentProofings(200);
                    lock (CacheLock)
                    {
                        foreach (var item in history)
                        {
                            if (item != null && !string.IsNullOrWhiteSpace(item.Input))
                            {
                                string k = item.Input.Trim();
                                if (!MemoryCache.ContainsKey(k)) MemoryCache[k] = item;
                            }
                        }
                    }
                }
                catch { }
            });
        }

        public static ProofingResult CheckCache(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            string key = input.Trim();
            lock (CacheLock)
            {
                ProofingResult cached;
                if (MemoryCache.TryGetValue(key, out cached) && cached != null && !string.IsNullOrWhiteSpace(cached.EnglishTranslation))
                {
                    return cached;
                }
            }
            return null;
        }

        public static ProofingResult Proofread(string input, PaletteConfig config, Action<string> onPartialCorrected, out string error)
        {
            return Proofread(input, config, onPartialCorrected, CancellationToken.None, out error);
        }

        public static ProofingResult Proofread(string input, PaletteConfig config, Action<string> onPartialCorrected, CancellationToken ct, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(input)) return null;

            string cleanInput = input.Trim();
            var cached = CheckCache(cleanInput);
            if (cached != null) return cached;

            if (string.IsNullOrWhiteSpace(config.ApiKey))
            {
                error = "Please configure your Gemini API Key in Settings (press Ctrl+S).";
                return null;
            }

            var modelsToTry = GeminiModelRegistry.GetOrderedModels(config.Model);

            string systemPrompt =
                "Expert German proofreader & grammar coach. Non-conversational. Write rule names, explanations, and advice in crisp English. " +
                "Check cases, gender, declensions, conjugations, Perfekt auxiliary, word order (V2/subordinate/te-ka-mo-lo), spelling, punctuation, naturalness. " +
                "Return STRICT JSON ONLY with exact key order: " +
                "\"isCorrect\" (bool), " +
                "\"correctedText\" (full corrected German text), " +
                "\"englishTranslation\" (accurate English meaning of what user wrote; if original accidentally meant something different, show \"You wrote: '...' -> Corrected: '...'\"), " +
                "\"cefrLevel\" (A1/A2/B1/B2/C1), " +
                "\"corrections\" ([{\"original\":\"\",\"corrected\":\"\",\"rule\":\"short English rule\",\"explanation\":\"1 crisp sentence\"}]; [] if correct), " +
                "\"advice\" (1-2 concise sentences of practical advice), " +
                "\"naturalAlternative\" (more idiomatic native phrasing or \"\").";

            var raceLock = new object();
            ProofingResult winnerResult = null;
            int streamOwner = -1;
            int activeCount = 0;
            int nextIndex = 0;
            var activeRequests = new List<HttpWebRequest>();
            var doneEvent = new ManualResetEventSlim(false);

            CancellationTokenRegistration cancelReg = default(CancellationTokenRegistration);
            if (ct.CanBeCanceled)
            {
                cancelReg = ct.Register(() =>
                {
                    lock (raceLock)
                    {
                        foreach (var r in activeRequests) { try { r.Abort(); } catch { } }
                        doneEvent.Set();
                    }
                });
            }

            Action launchNext = null;
            launchNext = () =>
            {
                string model;
                int attemptIdx;
                lock (raceLock)
                {
                    if (winnerResult != null || ct.IsCancellationRequested || nextIndex >= modelsToTry.Count) return;
                    attemptIdx = nextIndex++;
                    model = modelsToTry[attemptIdx];
                    activeCount++;
                }

                // 650ms hedge timer: if this model hasn't streamed a token yet, race the next model!
                bool gotFirstToken = false;
                var hedgeTimer = new System.Threading.Timer((_) =>
                {
                    bool shouldHedge = false;
                    lock (raceLock)
                    {
                        if (winnerResult == null && !gotFirstToken && !ct.IsCancellationRequested && streamOwner == -1)
                        {
                            shouldHedge = true;
                        }
                    }
                    if (shouldHedge) launchNext();
                }, null, 650, Timeout.Infinite);

                Task.Factory.StartNew(() =>
                {
                    HttpWebRequest req = null;
                    try
                    {
                        for (int retry = 0; retry < 2; retry++)
                        {
                            if (ct.IsCancellationRequested) break;
                            lock (raceLock) { if (winnerResult != null) break; }

                            string url = string.Format("https://generativelanguage.googleapis.com/v1beta/models/{0}:streamGenerateContent?alt=sse&key={1}", model, config.ApiKey);
                            req = (HttpWebRequest)WebRequest.Create(url);
                            req.Method = "POST";
                            req.ContentType = "application/json";
                            req.Accept = "text/event-stream";
                            req.Proxy = null;
                            req.KeepAlive = true;
                            req.Timeout = 10000;
                            req.ReadWriteTimeout = 10000;

                            lock (raceLock) { activeRequests.Add(req); }

                            var payloadObj = GeminiModelRegistry.BuildPayload(
                                model, systemPrompt, "German text to proofread:\n\"\"\"\n" + cleanInput + "\n\"\"\"", 0.2, true, 500);
                            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                            byte[] bytes = Encoding.UTF8.GetBytes(ser.Serialize(payloadObj));
                            using (var st = req.GetRequestStream()) st.Write(bytes, 0, bytes.Length);

                            try
                            {
                                using (var resp = (HttpWebResponse)req.GetResponse())
                                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                                {
                                    var rawJsonBuilder = new StringBuilder();
                                    string sseLine;
                                    bool partialEmitted = false;

                                    while ((sseLine = sr.ReadLine()) != null)
                                    {
                                        if (ct.IsCancellationRequested) return;
                                        lock (raceLock) { if (winnerResult != null) return; }

                                        string trimmed = sseLine.Trim();
                                        if (!trimmed.StartsWith("data:")) continue;
                                        string chunkJson = trimmed.Substring(5).Trim();
                                        if (string.IsNullOrEmpty(chunkJson) || chunkJson == "[DONE]") continue;

                                        try
                                        {
                                            var chunkObj = ser.Deserialize<Dictionary<string, object>>(chunkJson);
                                            string piece = ExtractSseText(chunkObj);
                                            if (string.IsNullOrEmpty(piece)) continue;

                                            if (!gotFirstToken)
                                            {
                                                gotFirstToken = true;
                                                try { hedgeTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                                                lock (raceLock)
                                                {
                                                    if (streamOwner == -1) streamOwner = attemptIdx;
                                                }
                                            }

                                            rawJsonBuilder.Append(piece);

                                            bool isOwner;
                                            lock (raceLock) { isOwner = (streamOwner == attemptIdx && winnerResult == null); }
                                            if (isOwner && !partialEmitted && onPartialCorrected != null)
                                            {
                                                string curr = rawJsonBuilder.ToString();
                                                var m = Regex.Match(curr, "\"correctedText\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                                                if (m.Success)
                                                {
                                                    try
                                                    {
                                                        string partialVal = ser.Deserialize<string>("\"" + m.Groups[1].Value + "\"");
                                                        if (!string.IsNullOrWhiteSpace(partialVal))
                                                        {
                                                            partialEmitted = true;
                                                            onPartialCorrected(partialVal);
                                                        }
                                                    }
                                                    catch { }
                                                }
                                            }
                                        }
                                        catch { }
                                    }

                                    var parsed = ParseProofingJson(rawJsonBuilder.ToString(), cleanInput, model, ser);
                                    if (parsed != null)
                                    {
                                        lock (raceLock)
                                        {
                                            if (winnerResult == null)
                                            {
                                                winnerResult = parsed;
                                                foreach (var r in activeRequests)
                                                {
                                                    if (r != req) { try { r.Abort(); } catch { } }
                                                }
                                                doneEvent.Set();
                                            }
                                        }
                                        return;
                                    }
                                }
                                break;
                            }
                            catch (WebException wex)
                            {
                                var errResp = wex.Response as HttpWebResponse;
                                if (errResp != null && (int)errResp.StatusCode == 400)
                                {
                                    string errBody = "";
                                    try { using (var er = new StreamReader(errResp.GetResponseStream(), Encoding.UTF8)) errBody = er.ReadToEnd(); } catch { }
                                    if (GeminiModelRegistry.TryDowngradeThinkingMode(model, errBody)) continue;
                                }
                                break;
                            }
                        }
                    }
                    catch { }
                    finally
                    {
                        try { hedgeTimer.Dispose(); } catch { }
                        bool launchBackup = false;
                        lock (raceLock)
                        {
                            activeCount--;
                            if (winnerResult == null && !ct.IsCancellationRequested)
                            {
                                if (nextIndex < modelsToTry.Count) launchBackup = true;
                                else if (activeCount <= 0) doneEvent.Set();
                            }
                            else if (activeCount <= 0)
                            {
                                doneEvent.Set();
                            }
                        }
                        if (launchBackup) launchNext();
                    }
                });
            };

            launchNext();
            doneEvent.Wait(14000);
            try { cancelReg.Dispose(); } catch { }
            try { doneEvent.Dispose(); } catch { }

            if (winnerResult != null)
            {
                lock (CacheLock)
                {
                    MemoryCache[cleanInput] = winnerResult;
                }
                return winnerResult;
            }

            if (!ct.IsCancellationRequested)
            {
                error = "Could not proofread text. Check network or API key in Settings (Ctrl+S).";
            }
            return null;
        }

        private static string ExtractSseText(Dictionary<string, object> chunkObj)
        {
            if (chunkObj == null || !chunkObj.ContainsKey("candidates")) return null;
            var cands = chunkObj["candidates"] as System.Collections.ArrayList;
            if (cands == null || cands.Count == 0) return null;
            var cand0 = cands[0] as Dictionary<string, object>;
            if (cand0 == null || !cand0.ContainsKey("content")) return null;
            var cnt = cand0["content"] as Dictionary<string, object>;
            if (cnt == null || !cnt.ContainsKey("parts")) return null;
            var parts = cnt["parts"] as System.Collections.ArrayList;
            if (parts == null || parts.Count == 0) return null;
            var p0 = parts[0] as Dictionary<string, object>;
            if (p0 == null || !p0.ContainsKey("text")) return null;
            return Convert.ToString(p0["text"]);
        }

        private static ProofingResult ParseProofingJson(string rawJson, string cleanInput, string model, JavaScriptSerializer ser)
        {
            rawJson = (rawJson ?? "").Trim();
            if (rawJson.StartsWith("```json")) rawJson = rawJson.Substring(7);
            if (rawJson.StartsWith("```")) rawJson = rawJson.Substring(3);
            if (rawJson.EndsWith("```")) rawJson = rawJson.Substring(0, rawJson.Length - 3);
            rawJson = rawJson.Trim();
            if (string.IsNullOrEmpty(rawJson)) return null;

            var data = ser.Deserialize<Dictionary<string, object>>(rawJson);
            if (data == null) return null;

            var res = new ProofingResult();
            res.Input = cleanInput;
            res.ModelUsed = model;

            if (data.ContainsKey("isCorrect") && data["isCorrect"] != null)
            {
                try { res.IsCorrect = Convert.ToBoolean(data["isCorrect"]); } catch { }
            }
            if (data.ContainsKey("correctedText")) res.CorrectedText = Convert.ToString(data["correctedText"]);
            if (data.ContainsKey("englishTranslation")) res.EnglishTranslation = Convert.ToString(data["englishTranslation"]);
            if (data.ContainsKey("cefrLevel")) res.CefrLevel = Convert.ToString(data["cefrLevel"]);
            if (data.ContainsKey("advice")) res.Advice = Convert.ToString(data["advice"]);
            if (data.ContainsKey("naturalAlternative")) res.NaturalAlternative = Convert.ToString(data["naturalAlternative"]);

            if (data.ContainsKey("corrections"))
            {
                var corrList = data["corrections"] as System.Collections.ArrayList;
                if (corrList != null)
                {
                    foreach (var item in corrList)
                    {
                        var cDict = item as Dictionary<string, object>;
                        if (cDict != null)
                        {
                            var pc = new ProofingCorrection
                            {
                                Original = cDict.ContainsKey("original") ? Convert.ToString(cDict["original"]) : "",
                                Corrected = cDict.ContainsKey("corrected") ? Convert.ToString(cDict["corrected"]) : "",
                                Rule = cDict.ContainsKey("rule") ? Convert.ToString(cDict["rule"]) : "",
                                Explanation = cDict.ContainsKey("explanation") ? Convert.ToString(cDict["explanation"]) : ""
                            };
                            if (!string.IsNullOrWhiteSpace(pc.Original) || !string.IsNullOrWhiteSpace(pc.Corrected) || !string.IsNullOrWhiteSpace(pc.Explanation))
                            {
                                res.Corrections.Add(pc);
                            }
                        }
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(res.CorrectedText)) res.CorrectedText = cleanInput;
            if (res.Corrections.Count == 0 && string.Equals(res.CorrectedText.Trim(), cleanInput, StringComparison.Ordinal))
            {
                res.IsCorrect = true;
            }
            return res;
        }
    }

    // ==========================================
    // TIER 2: HEDGED STREAMING GEMINI TRANSLATION ENGINE
    // ==========================================
    public class GeminiTranslator
    {
        [DllImport("psapi.dll")]
        private static extern int EmptyWorkingSet(IntPtr hwProc);

        public static void TrimMemory()
        {
            try
            {
                GC.Collect(2, GCCollectionMode.Forced);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Forced);
                EmptyWorkingSet(Process.GetCurrentProcess().Handle);
            }
            catch { }
        }

        private static readonly Dictionary<string, TranslationResult> MemoryCache =
            new Dictionary<string, TranslationResult>(StringComparer.OrdinalIgnoreCase);
        private static readonly object CacheLock = new object();
        private static DateTime lastPrewarmTime = DateTime.MinValue;

        public static void WarmCache()
        {
            Task.Factory.StartNew(() =>
            {
                try
                {
                    var history = LocalHistoryManager.GetRecentTranslations(120);
                    lock (CacheLock)
                    {
                        foreach (var item in history)
                        {
                            if (item != null && !string.IsNullOrWhiteSpace(item.Input))
                            {
                                string k = item.Input.Trim();
                                if (!MemoryCache.ContainsKey(k)) MemoryCache[k] = item;
                            }
                        }
                    }
                }
                catch { }

                SqliteDictionary.Initialize();
                TrimMemory();
            });
        }

        public static void PrewarmConnection(string apiKey, string model = "gemini-3.5-flash-lite")
        {
            // Always keep NMT socket warm too!
            FastNmtTranslator.Prewarm();

            if (string.IsNullOrWhiteSpace(apiKey)) return;
            GeminiModelRegistry.RefreshModelsAsync(apiKey);

            if ((DateTime.UtcNow - lastPrewarmTime).TotalSeconds < 25) return;
            lastPrewarmTime = DateTime.UtcNow;

            string m = string.IsNullOrWhiteSpace(model) ? "gemini-3.5-flash-lite" : model.Trim();
            Task.Factory.StartNew(() =>
            {
                try
                {
                    // Configure long-lived keep-alive on Google endpoints
                    var sp1 = ServicePointManager.FindServicePoint(new Uri("https://generativelanguage.googleapis.com"));
                    sp1.ConnectionLeaseTimeout = 120000;
                    sp1.MaxIdleTime = 120000;
                    var sp2 = ServicePointManager.FindServicePoint(new Uri("https://translate.googleapis.com"));
                    sp2.ConnectionLeaseTimeout = 120000;
                    sp2.MaxIdleTime = 120000;

                    // Lightweight 200 OK GET keeps the TLS keep-alive pipeline genuinely warm!
                    string url = string.Format("https://generativelanguage.googleapis.com/v1beta/models/{0}?key={1}", m, apiKey);
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.Method = "GET";
                    req.Proxy = null;
                    req.KeepAlive = true;
                    req.Timeout = 3500;
                    using (var resp = req.GetResponse())
                    using (var sr = new StreamReader(resp.GetResponseStream()))
                    {
                        sr.ReadToEnd();
                    }
                }
                catch { }
            });
        }

        public static TranslationResult CheckFullCache(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            string key = input.Trim();

            lock (CacheLock)
            {
                TranslationResult cached;
                if (MemoryCache.TryGetValue(key, out cached))
                {
                    if (cached != null && cached.ModelUsed != "offline-dictionary" && cached.ModelUsed != "fast-nmt" &&
                        (!string.IsNullOrEmpty(cached.Example) || !string.IsNullOrEmpty(cached.Alternatives)))
                    {
                        return cached;
                    }
                }
            }
            return null;
        }

        public static TranslationResult CheckOfflineDict(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            return SqliteDictionary.Lookup(input);
        }

        public static string ProbeBestModel(string apiKey)
        {
            List<string> dummy;
            string msg;
            return GeminiModelRegistry.BenchmarkFastestModel(apiKey, out dummy, out msg);
        }

        // Compact, high-precision systemInstruction (~220 tokens -> fast prefill & server prefix cache!)
        private static readonly string CompactSystemInstruction =
            "Cold, non-conversational bilingual DE<->EN translator & German grammar coach. NEVER answer questions conversationally; translate literally/naturally.\n" +
            "RULES:\n" +
            "1. SENTENCES/CLAUSES: Translate the ENTIRE sentence completely (never collapse to 1 noun). Set partOfSpeech=\"sentence\", article=\"\", gender=\"\", plural=\"\". Put 2-3 alternative phrasings in alternatives, explain structure/idiom/case in grammarTip.\n" +
            "2. SINGLE WORDS/TERMS: Put direct translation WITHOUT article in translation. For ANY German noun (BOTH EN->DE and DE->EN!): ALWAYS set gender (\"masculine\"/\"feminine\"/\"neuter\"), plural (\"die ...\"), and for EN->DE set article (\"der\"/\"die\"/\"das\"; for DE->EN set article=\"\"). " +
            "For nouns, grammarTip MUST state gender, nominative article, genitive singular (e.g. 'des Hundes', 'der Katze'), and plural like: \"As a [gender] noun in German, '[Word]' takes the article '[der/die/das]' in the nominative case and [adds '-es'/adds '-s'/takes no ending] in the genitive singular ('[des/der ...]') and '[...]' in the plural ('[die ...]').\"\n" +
            "3. EXAMPLES: Give 2 distinct German examples + English translations (1 everyday, 1 formal/contrasting).\n" +
            "Return STRICT RAW JSON ONLY in this EXACT key order:\n" +
            "{\"detectedLanguage\":\"en|de\",\"translation\":\"\",\"article\":\"\",\"gender\":\"\",\"plural\":\"\",\"partOfSpeech\":\"sentence|noun|verb|adjective|idiom|phrase\",\"verbForms\":\"\",\"governance\":\"\",\"alternatives\":\"\",\"grammarTip\":\"\",\"example\":\"\",\"exampleTranslation\":\"\",\"example2\":\"\",\"example2Translation\":\"\"}";

        public static TranslationResult TranslateHedged(
            string input,
            PaletteConfig config,
            TranslationResult seedPreview,
            Action<TranslationResult> onProgressiveUpdate,
            CancellationToken ct,
            out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(input)) return null;
            string cleanInput = input.Trim();

            var cached = CheckFullCache(cleanInput);
            if (cached != null) return cached;

            if (string.IsNullOrWhiteSpace(config.ApiKey))
            {
                error = "Please configure your Gemini API Key in Settings (press Ctrl+S).";
                return null;
            }

            var modelsToTry = GeminiModelRegistry.GetOrderedModels(config.Model);

            var raceLock = new object();
            TranslationResult winnerResult = null;
            int streamOwner = -1;
            int activeCount = 0;
            int nextIndex = 0;
            var activeRequests = new List<HttpWebRequest>();
            var doneEvent = new ManualResetEventSlim(false);

            CancellationTokenRegistration cancelReg = default(CancellationTokenRegistration);
            if (ct.CanBeCanceled)
            {
                cancelReg = ct.Register(() =>
                {
                    lock (raceLock)
                    {
                        foreach (var r in activeRequests) { try { r.Abort(); } catch { } }
                        doneEvent.Set();
                    }
                });
            }

            Action launchNext = null;
            launchNext = () =>
            {
                string model;
                int attemptIdx;
                lock (raceLock)
                {
                    if (winnerResult != null || ct.IsCancellationRequested || nextIndex >= modelsToTry.Count) return;
                    attemptIdx = nextIndex++;
                    model = modelsToTry[attemptIdx];
                    activeCount++;
                }

                bool gotFirstToken = false;
                int hedgeDelay = (attemptIdx == 0) ? 650 : 950;
                var hedgeTimer = new System.Threading.Timer((_) =>
                {
                    bool shouldHedge = false;
                    lock (raceLock)
                    {
                        if (winnerResult == null && !gotFirstToken && !ct.IsCancellationRequested && streamOwner == -1)
                        {
                            shouldHedge = true;
                        }
                    }
                    if (shouldHedge) launchNext();
                }, null, hedgeDelay, Timeout.Infinite);

                Task.Factory.StartNew(() =>
                {
                    HttpWebRequest req = null;
                    try
                    {
                        for (int retry = 0; retry < 2; retry++)
                        {
                            if (ct.IsCancellationRequested) break;
                            lock (raceLock) { if (winnerResult != null) break; }

                            string url = string.Format("https://generativelanguage.googleapis.com/v1beta/models/{0}:streamGenerateContent?alt=sse&key={1}", model, config.ApiKey);
                            req = (HttpWebRequest)WebRequest.Create(url);
                            req.Method = "POST";
                            req.ContentType = "application/json";
                            req.Accept = "text/event-stream";
                            req.Proxy = null;
                            req.KeepAlive = true;
                            req.Timeout = 10000;
                            req.ReadWriteTimeout = 10000;

                            lock (raceLock) { activeRequests.Add(req); }

                            var payloadObj = GeminiModelRegistry.BuildPayload(
                                model, CompactSystemInstruction, cleanInput, 0.15, true, 520);
                            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                            byte[] bytes = Encoding.UTF8.GetBytes(ser.Serialize(payloadObj));
                            using (var st = req.GetRequestStream()) st.Write(bytes, 0, bytes.Length);

                            try
                            {
                                using (var resp = (HttpWebResponse)req.GetResponse())
                                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                                {
                                    var rawJsonBuilder = new StringBuilder();
                                    string sseLine;
                                    int lastMilestone = 0;

                                    while ((sseLine = sr.ReadLine()) != null)
                                    {
                                        if (ct.IsCancellationRequested) return;
                                        lock (raceLock) { if (winnerResult != null) return; }

                                        string trimmed = sseLine.Trim();
                                        if (!trimmed.StartsWith("data:")) continue;
                                        string chunkJson = trimmed.Substring(5).Trim();
                                        if (string.IsNullOrEmpty(chunkJson) || chunkJson == "[DONE]") continue;

                                        try
                                        {
                                            var chunkObj = ser.Deserialize<Dictionary<string, object>>(chunkJson);
                                            string piece = ExtractSseText(chunkObj);
                                            if (string.IsNullOrEmpty(piece)) continue;

                                            if (!gotFirstToken)
                                            {
                                                gotFirstToken = true;
                                                try { hedgeTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                                                lock (raceLock)
                                                {
                                                    if (streamOwner == -1) streamOwner = attemptIdx;
                                                }
                                            }

                                            rawJsonBuilder.Append(piece);

                                            bool isOwner;
                                            lock (raceLock) { isOwner = (streamOwner == attemptIdx && winnerResult == null); }
                                            if (isOwner && onProgressiveUpdate != null)
                                            {
                                                TranslationResult partial;
                                                int milestone = TryExtractProgressive(rawJsonBuilder.ToString(), cleanInput, model, seedPreview, ser, lastMilestone, out partial);
                                                if (milestone > lastMilestone && partial != null)
                                                {
                                                    lastMilestone = milestone;
                                                    onProgressiveUpdate(partial);
                                                }
                                            }
                                        }
                                        catch { }
                                    }

                                    var parsed = ParseFinalJson(rawJsonBuilder.ToString(), cleanInput, model, ser);
                                    if (parsed != null && !string.IsNullOrWhiteSpace(parsed.Translation))
                                    {
                                        EnforceSingleWordGender(parsed, seedPreview);
                                        lock (raceLock)
                                        {
                                            if (winnerResult == null)
                                            {
                                                winnerResult = parsed;
                                                foreach (var r in activeRequests)
                                                {
                                                    if (r != req) { try { r.Abort(); } catch { } }
                                                }
                                                doneEvent.Set();
                                            }
                                        }
                                        return;
                                    }
                                }
                                break;
                            }
                            catch (WebException wex)
                            {
                                var errResp = wex.Response as HttpWebResponse;
                                if (errResp != null && (int)errResp.StatusCode == 400)
                                {
                                    string errBody = "";
                                    try { using (var er = new StreamReader(errResp.GetResponseStream(), Encoding.UTF8)) errBody = er.ReadToEnd(); } catch { }
                                    if (GeminiModelRegistry.TryDowngradeThinkingMode(model, errBody)) continue;
                                }
                                break;
                            }
                        }
                    }
                    catch { }
                    finally
                    {
                        try { hedgeTimer.Dispose(); } catch { }
                        bool launchBackup = false;
                        lock (raceLock)
                        {
                            activeCount--;
                            if (winnerResult == null && !ct.IsCancellationRequested)
                            {
                                if (nextIndex < modelsToTry.Count) launchBackup = true;
                                else if (activeCount <= 0) doneEvent.Set();
                            }
                            else if (activeCount <= 0)
                            {
                                doneEvent.Set();
                            }
                        }
                        if (launchBackup) launchNext();
                    }
                });
            };

            launchNext();
            doneEvent.Wait(14000);
            try { cancelReg.Dispose(); } catch { }
            try { doneEvent.Dispose(); } catch { }

            if (winnerResult != null)
            {
                lock (CacheLock)
                {
                    MemoryCache[cleanInput] = winnerResult;
                }
                return winnerResult;
            }

            if (!ct.IsCancellationRequested)
            {
                error = "Could not translate. Check network or API key in Settings (Ctrl+S).";
            }
            return null;
        }

        private static string ExtractSseText(Dictionary<string, object> chunkObj)
        {
            if (chunkObj == null || !chunkObj.ContainsKey("candidates")) return null;
            var cands = chunkObj["candidates"] as System.Collections.ArrayList;
            if (cands == null || cands.Count == 0) return null;
            var cand0 = cands[0] as Dictionary<string, object>;
            if (cand0 == null || !cand0.ContainsKey("content")) return null;
            var cnt = cand0["content"] as Dictionary<string, object>;
            if (cnt == null || !cnt.ContainsKey("parts")) return null;
            var parts = cnt["parts"] as System.Collections.ArrayList;
            if (parts == null || parts.Count == 0) return null;
            var p0 = parts[0] as Dictionary<string, object>;
            if (p0 == null || !p0.ContainsKey("text")) return null;
            return Convert.ToString(p0["text"]);
        }

        private static string ExtractJsonStringField(string buf, string key, JavaScriptSerializer ser)
        {
            var m = Regex.Match(buf, "\"" + key + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            if (!m.Success) return null;
            try
            {
                return ser.Deserialize<string>("\"" + m.Groups[1].Value + "\"");
            }
            catch
            {
                return m.Groups[1].Value;
            }
        }

        private static int TryExtractProgressive(
            string buf, string input, string model, TranslationResult seedPreview,
            JavaScriptSerializer ser, int prevMilestone, out TranslationResult partial)
        {
            partial = null;
            string trans = ExtractJsonStringField(buf, "translation", ser);
            if (string.IsNullOrWhiteSpace(trans)) return prevMilestone;

            string lang = ExtractJsonStringField(buf, "detectedLanguage", ser) ?? (seedPreview != null ? seedPreview.DetectedLanguage : "en");
            string art = ExtractJsonStringField(buf, "article", ser);
            string gen = ExtractJsonStringField(buf, "gender", ser);
            string pl = ExtractJsonStringField(buf, "plural", ser);
            string pos = ExtractJsonStringField(buf, "partOfSpeech", ser);
            string verbs = ExtractJsonStringField(buf, "verbForms", ser);
            string gov = ExtractJsonStringField(buf, "governance", ser);
            string alt = ExtractJsonStringField(buf, "alternatives", ser);
            string tip = ExtractJsonStringField(buf, "grammarTip", ser);
            string ex1 = ExtractJsonStringField(buf, "example", ser);
            string ex1t = ExtractJsonStringField(buf, "exampleTranslation", ser);

            int milestone = 1;
            if (pos != null || gen != null) milestone = 2;
            if (!string.IsNullOrEmpty(tip) || !string.IsNullOrEmpty(alt)) milestone = 3;
            if (!string.IsNullOrEmpty(ex1) && !string.IsNullOrEmpty(ex1t)) milestone = 4;

            if (milestone <= prevMilestone) return prevMilestone;

            partial = new TranslationResult
            {
                Input = input,
                ModelUsed = model,
                DetectedLanguage = lang ?? "en",
                Translation = trans,
                Article = art ?? (seedPreview != null ? seedPreview.Article : ""),
                Gender = !string.IsNullOrEmpty(gen) ? gen : (seedPreview != null ? seedPreview.Gender : ""),
                Plural = !string.IsNullOrEmpty(pl) ? pl : (seedPreview != null ? seedPreview.Plural : ""),
                PartOfSpeech = !string.IsNullOrEmpty(pos) ? pos : (seedPreview != null ? seedPreview.PartOfSpeech : ""),
                VerbForms = verbs ?? "",
                Governance = gov ?? "",
                Alternatives = alt ?? "",
                GrammarTip = tip ?? "",
                Example = ex1 ?? "",
                ExampleTranslation = ex1t ?? ""
            };

            EnforceSingleWordGender(partial, seedPreview);
            return milestone;
        }

        private static void EnforceSingleWordGender(TranslationResult res, TranslationResult seedPreview)
        {
            if (res == null) return;
            bool isSentence = string.Equals(res.PartOfSpeech, "sentence", StringComparison.OrdinalIgnoreCase)
                || ((res.Input ?? "").Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length > 2);
            if (isSentence) return;

            // Backfill gender/article/plural from SQLite or seed preview if missing on a noun
            if (string.IsNullOrEmpty(res.Gender))
            {
                if (!string.IsNullOrEmpty(res.Article))
                {
                    string a = res.Article.Trim().ToLowerInvariant();
                    if (a == "der") res.Gender = "masculine";
                    else if (a == "die") res.Gender = "feminine";
                    else if (a == "das") res.Gender = "neuter";
                }
                else if (seedPreview != null && !string.IsNullOrEmpty(seedPreview.Gender))
                {
                    res.Gender = seedPreview.Gender;
                    if (string.IsNullOrEmpty(res.Plural)) res.Plural = seedPreview.Plural;
                }
                else
                {
                    string germanCandidate = (res.DetectedLanguage == "de") ? res.Input : res.Translation;
                    var meta = SqliteDictionary.LookupGermanMeta(germanCandidate);
                    if (meta != null)
                    {
                        res.Gender = meta.Gender;
                        if (string.IsNullOrEmpty(res.Plural)) res.Plural = meta.Plural;
                        if (string.IsNullOrEmpty(res.PartOfSpeech)) res.PartOfSpeech = meta.PartOfSpeech;
                    }
                }
            }

            if (res.DetectedLanguage == "de")
            {
                res.Article = ""; // DE->EN shows English translation + Gender badge pill (never "der apple")
            }
            else if (string.IsNullOrEmpty(res.Article) && !string.IsNullOrEmpty(res.Gender))
            {
                res.Article = SqliteDictionary.ArticleFromGender(res.Gender);
            }
        }

        private static TranslationResult ParseFinalJson(string rawJson, string input, string model, JavaScriptSerializer ser)
        {
            rawJson = (rawJson ?? "").Trim();
            if (rawJson.StartsWith("```json")) rawJson = rawJson.Substring(7);
            if (rawJson.StartsWith("```")) rawJson = rawJson.Substring(3);
            if (rawJson.EndsWith("```")) rawJson = rawJson.Substring(0, rawJson.Length - 3);
            rawJson = rawJson.Trim();
            if (string.IsNullOrEmpty(rawJson)) return null;

            var data = ser.Deserialize<Dictionary<string, object>>(rawJson);
            if (data == null) return null;

            var res = new TranslationResult();
            res.Input = input;
            res.ModelUsed = model;
            if (data.ContainsKey("detectedLanguage")) res.DetectedLanguage = Convert.ToString(data["detectedLanguage"]);
            if (data.ContainsKey("translation")) res.Translation = Convert.ToString(data["translation"]);
            if (data.ContainsKey("article")) res.Article = Convert.ToString(data["article"]);
            if (data.ContainsKey("gender")) res.Gender = Convert.ToString(data["gender"]);
            if (data.ContainsKey("plural")) res.Plural = Convert.ToString(data["plural"]);
            if (data.ContainsKey("partOfSpeech")) res.PartOfSpeech = Convert.ToString(data["partOfSpeech"]);
            if (data.ContainsKey("verbForms")) res.VerbForms = Convert.ToString(data["verbForms"]);
            if (data.ContainsKey("governance")) res.Governance = Convert.ToString(data["governance"]);
            if (data.ContainsKey("alternatives"))
            {
                var altVal = data["alternatives"];
                if (altVal is System.Collections.ArrayList)
                {
                    var altList = (System.Collections.ArrayList)altVal;
                    var listItems = new List<string>();
                    foreach (var item in altList)
                    {
                        if (item != null) listItems.Add(item.ToString().Trim());
                    }
                    res.Alternatives = string.Join(", ", listItems.ToArray());
                }
                else
                {
                    res.Alternatives = Convert.ToString(altVal);
                }
            }
            if (data.ContainsKey("grammarTip")) res.GrammarTip = Convert.ToString(data["grammarTip"]);
            if (data.ContainsKey("example")) res.Example = Convert.ToString(data["example"]);
            if (data.ContainsKey("exampleTranslation")) res.ExampleTranslation = Convert.ToString(data["exampleTranslation"]);
            if (data.ContainsKey("example2")) res.Example2 = Convert.ToString(data["example2"]);
            if (data.ContainsKey("example2Translation")) res.Example2Translation = Convert.ToString(data["example2Translation"]);
            if (data.ContainsKey("examples"))
            {
                var exList = data["examples"] as System.Collections.ArrayList;
                if (exList != null && exList.Count > 0)
                {
                    var ex0 = exList[0] as Dictionary<string, object>;
                    if (ex0 != null)
                    {
                        if (ex0.ContainsKey("german")) res.Example = Convert.ToString(ex0["german"]);
                        if (ex0.ContainsKey("english")) res.ExampleTranslation = Convert.ToString(ex0["english"]);
                    }
                    if (exList.Count > 1)
                    {
                        var ex1 = exList[1] as Dictionary<string, object>;
                        if (ex1 != null)
                        {
                            if (ex1.ContainsKey("german")) res.Example2 = Convert.ToString(ex1["german"]);
                            if (ex1.ContainsKey("english")) res.Example2Translation = Convert.ToString(ex1["english"]);
                        }
                    }
                }
            }
            return res;
        }
    }

    // ==========================================
    // PER-MONITOR HIGH-DPI SCALING HELPER (100% - 300%+)
    // ==========================================
    public static class DpiHelper
    {
        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const int MDT_EFFECTIVE_DPI = 0;

        public static float GetScaleForPoint(Point pt)
        {
            try
            {
                IntPtr hMon = MonitorFromPoint(new POINT { X = pt.X, Y = pt.Y }, MONITOR_DEFAULTTONEAREST);
                if (hMon != IntPtr.Zero)
                {
                    uint dx, dy;
                    if (GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out dx, out dy) == 0 && dx >= 96)
                    {
                        return dx / 96.0f;
                    }
                }
            }
            catch { }
            return GetSystemScale();
        }

        public static float GetScaleForWindow(IntPtr hwnd)
        {
            try
            {
                if (hwnd != IntPtr.Zero)
                {
                    IntPtr hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                    if (hMon != IntPtr.Zero)
                    {
                        uint dx, dy;
                        if (GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out dx, out dy) == 0 && dx >= 96)
                        {
                            return dx / 96.0f;
                        }
                    }
                }
            }
            catch { }
            return GetSystemScale();
        }

        public static float GetSystemScale()
        {
            try
            {
                using (var g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    if (g.DpiX >= 96f) return g.DpiX / 96.0f;
                }
            }
            catch { }
            return 1.0f;
        }

        public static int S(int px, float scale)
        {
            return (int)Math.Round(px * scale);
        }

        public static Padding SP(int left, int top, int right, int bottom, float scale)
        {
            return new Padding(S(left, scale), S(top, scale), S(right, scale), S(bottom, scale));
        }

        public static Padding SP(int all, float scale)
        {
            int v = S(all, scale);
            return new Padding(v);
        }

        public static Font CreateFont(string family, float ptSize, FontStyle style, float scale)
        {
            float pxSize = ptSize * (96.0f / 72.0f) * scale;
            return new Font(family, pxSize, style, GraphicsUnit.Pixel);
        }
    }

    // ==========================================
    // SLEEK ROUNDED COMMAND PALETTE WITH COLORFUL BUBBLES (DPI-AWARE)
    // ==========================================
    public class PaletteForm : Form
    {
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpdwProcessId);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("uxtheme.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        public static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

        private const int CS_DROPSHADOW = 0x00020000;
        private const int SW_RESTORE = 9;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= CS_DROPSHADOW;
                return cp;
            }
        }

        // Top Bar Controls
        private TextBox txtInput;
        private Button btnHistory;
        private ProgressBar prgLoading;

        // Content Views
        private Panel pnlResultsWrapper;
        private FlowLayoutPanel flpContent;
        private Panel pnlHistoryWrapper;
        private Panel pnlHistHeader;
        private Label lblHistTitle;
        private Label lblHistHint;
        private FlowLayoutPanel flpHistoryList;

        // Content Bubbles & Badges
        private Panel pnlTitleRow;
        private FlowLayoutPanel flpPrimaryWord;
        private Label lblArticleWord;
        private Label lblMainWord;
        private Label lblDirectionBadge;

        private FlowLayoutPanel flpBadgesCard;
        private Label lblGenderBadge;
        private Label lblPosBadge;
        private Label lblPluralBadge;

        private FlowLayoutPanel pnlConjugationBubble;
        private Label lblVerbForms;

        private FlowLayoutPanel pnlGovernanceBubble;
        private Label lblGovernance;

        private FlowLayoutPanel pnlSynonymsBubble;
        private Label lblAlternatives;

        private FlowLayoutPanel pnlTipBubble;
        private Label lblGrammarTip;

        private FlowLayoutPanel pnlExample1Bubble;
        private Label lblExample1;
        private Label lblExampleTrans1;

        private FlowLayoutPanel pnlExample2Bubble;
        private Label lblExample2;
        private Label lblExampleTrans2;

        private List<FlowLayoutPanel> allBubbles = new List<FlowLayoutPanel>();
        private List<Label> allBubbleHeaders = new List<Label>();

        private FlowLayoutPanel flpActions;
        private Button btnCopy;
        private Label lblToast;

        private PaletteConfig config;
        private TranslationResult currentResult;
        private string lastTranslatedQuery = "";

        private bool isSummoning = false;
        private bool isOpeningModal = false;
        private bool hasBeenFocused = false;
        private int historySelectedIndex = -1;

        // Non-blocking cancellation & 250ms speculative typing-pause prefetch
        private int activeRequestSeq = 0;
        private CancellationTokenSource activeCts = null;
        private System.Windows.Forms.Timer prefetchTimer;
        private CancellationTokenSource prefetchCts = null;

        // Dynamic DPI-scaled dimensions (base logical DIPs: 660 x 66)
        private float dpiScale = 1.0f;
        private int formWidth = 660;
        private int collapsedHeight = 66;
        private int contentWidth = 609;

        private int S(int px) { return DpiHelper.S(px, dpiScale); }
        private Padding SP(int l, int t, int r, int b) { return DpiHelper.SP(l, t, r, b, dpiScale); }
        private Font F(string fam, float pt, FontStyle st = FontStyle.Regular) { return DpiHelper.CreateFont(fam, pt, st, dpiScale); }

        public PaletteForm(PaletteConfig cfg)
        {
            this.config = cfg;
            this.AutoScaleMode = AutoScaleMode.None;
            this.dpiScale = DpiHelper.GetScaleForPoint(Cursor.Position);
            InitializeComponent();

            prefetchTimer = new System.Windows.Forms.Timer { Interval = 250 };
            prefetchTimer.Tick += PrefetchTimer_Tick;
        }

        private void PrefetchTimer_Tick(object sender, EventArgs e)
        {
            prefetchTimer.Stop();
            string q = (txtInput.Text ?? "").Trim();
            if (q.Length < 2) return;
            if (GeminiTranslator.CheckFullCache(q) != null) return;
            if (GeminiTranslator.CheckOfflineDict(q) != null) return;
            if (FastNmtTranslator.GetSpeculative(q) != null) return;

            try { if (prefetchCts != null) { prefetchCts.Cancel(); prefetchCts.Dispose(); } } catch { }
            prefetchCts = new CancellationTokenSource();
            var ct = prefetchCts.Token;

            // Free Tier 1 NMT speculative prefetch (0 Gemini tokens spent while typing!)
            Task.Factory.StartNew(() =>
            {
                try { FastNmtTranslator.TranslateFast(q, ct); } catch { }
            });
        }

        private void InitializeComponent()
        {
            this.Text = "German Palette";
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.Manual;
            this.ShowInTaskbar = true;
            this.TopMost = true;
            try
            {
                string icoPath = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "app.ico");
                if (File.Exists(icoPath)) this.Icon = new Icon(icoPath);
            }
            catch { }
            this.DoubleBuffered = true;
            this.Opacity = 0.98;
            this.BackColor = Color.FromArgb(24, 25, 28);

            // Seamless Input Line
            txtInput = new TextBox
            {
                ForeColor = Color.FromArgb(248, 250, 252),
                BackColor = Color.FromArgb(24, 25, 28),
                BorderStyle = BorderStyle.None,
                Multiline = true,
                WordWrap = false
            };
            txtInput.KeyDown += TxtInput_KeyDown;
            txtInput.KeyPress += (s, e) =>
            {
                if (e.KeyChar == (char)Keys.Escape || e.KeyChar == (char)Keys.Enter)
                {
                    e.Handled = true; // Completely silences native Windows error ding!
                }
            };
            txtInput.TextChanged += TxtInput_TextChanged;

            // Anti-aliased Vector Clock Button on right
            btnHistory = new Button
            {
                BackColor = Color.Transparent,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btnHistory.FlatAppearance.BorderSize = 0;
            btnHistory.FlatAppearance.MouseOverBackColor = Color.FromArgb(45, 48, 58);
            btnHistory.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float sc = dpiScale;
                using (var pen = new Pen(Color.FromArgb(180, 190, 205), 1.8f * sc))
                {
                    g.DrawEllipse(pen, 7f * sc, 7f * sc, 17f * sc, 17f * sc);
                    g.DrawLine(pen, 15.5f * sc, 15.5f * sc, 15.5f * sc, 11f * sc);
                    g.DrawLine(pen, 15.5f * sc, 15.5f * sc, 19.5f * sc, 15.5f * sc);
                }
            };
            btnHistory.Click += (s, e) => ToggleHistoryView();

            var tip = new ToolTip();
            tip.SetToolTip(btnHistory, "Translation History (Tab)");

            // Slim loading line
            prgLoading = new ProgressBar
            {
                Style = ProgressBarStyle.Marquee,
                Visible = false
            };

            // ==========================================
            // RESULTS VIEW CONTAINER
            // ==========================================
            pnlResultsWrapper = new Panel
            {
                BackColor = Color.FromArgb(24, 25, 28),
                Visible = false,
                AutoScroll = true
            };
            SetWindowTheme(pnlResultsWrapper.Handle, "DarkMode_Explorer", null);

            flpContent = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.Transparent
            };

            // 1. Header Row
            pnlTitleRow = new Panel
            {
                BackColor = Color.Transparent
            };

            flpPrimaryWord = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.Transparent
            };

            lblArticleWord = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(74, 222, 128),
                Visible = false
            };

            lblMainWord = new Label
            {
                AutoSize = true,
                ForeColor = Color.White
            };

            flpPrimaryWord.Controls.Add(lblArticleWord);
            flpPrimaryWord.Controls.Add(lblMainWord);

            lblDirectionBadge = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(148, 163, 184),
                BackColor = Color.FromArgb(36, 40, 50),
                Text = "EN → DE"
            };
            lblDirectionBadge.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(55, 62, 75), Math.Max(1f, dpiScale)))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, lblDirectionBadge.Width - 1, lblDirectionBadge.Height - 1);
                }
            };

            pnlTitleRow.Controls.Add(flpPrimaryWord);
            pnlTitleRow.Controls.Add(lblDirectionBadge);
            flpContent.Controls.Add(pnlTitleRow);

            // 2. Badges Bubble (Grammar Pill Box)
            flpBadgesCard = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.Transparent
            };

            lblGenderBadge = CreatePillBadge();
            lblPosBadge = CreatePillBadge();
            lblPluralBadge = CreatePillBadge();

            flpBadgesCard.Controls.Add(lblGenderBadge);
            flpBadgesCard.Controls.Add(lblPosBadge);
            flpBadgesCard.Controls.Add(lblPluralBadge);
            flpContent.Controls.Add(flpBadgesCard);

            // 3. Verb Conjugation Bubble (Navy / Cyan Tint)
            pnlConjugationBubble = CreateBubbleCard(Color.FromArgb(24, 38, 50), Color.FromArgb(42, 80, 105));
            var lblConjHeader = CreateBubbleHeader("⚡ CONJUGATION", Color.FromArgb(56, 189, 248));
            lblVerbForms = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(224, 242, 254),
                Margin = new Padding(0)
            };
            pnlConjugationBubble.Controls.Add(lblConjHeader);
            pnlConjugationBubble.Controls.Add(lblVerbForms);
            flpContent.Controls.Add(pnlConjugationBubble);

            // 4. Usage & Case Bubble (Warm Gold / Amber Tint)
            pnlGovernanceBubble = CreateBubbleCard(Color.FromArgb(42, 36, 24), Color.FromArgb(90, 75, 45));
            var lblGovHeader = CreateBubbleHeader("📌 USAGE & CASE", Color.FromArgb(251, 191, 36));
            lblGovernance = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(254, 243, 199),
                Margin = new Padding(0)
            };
            pnlGovernanceBubble.Controls.Add(lblGovHeader);
            pnlGovernanceBubble.Controls.Add(lblGovernance);
            flpContent.Controls.Add(pnlGovernanceBubble);

            // 5. Synonyms Bubble (Violet / Purple Tint)
            pnlSynonymsBubble = CreateBubbleCard(Color.FromArgb(36, 30, 48), Color.FromArgb(78, 60, 105));
            var lblSynHeader = CreateBubbleHeader("🔄 SYNONYMS & ALTERNATIVES", Color.FromArgb(192, 132, 252));
            lblAlternatives = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(243, 232, 255),
                Margin = new Padding(0)
            };
            pnlSynonymsBubble.Controls.Add(lblSynHeader);
            pnlSynonymsBubble.Controls.Add(lblAlternatives);
            flpContent.Controls.Add(pnlSynonymsBubble);

            // 6. Grammar Tip Bubble (Deep Sapphire / Indigo Tint)
            pnlTipBubble = CreateBubbleCard(Color.FromArgb(26, 38, 58), Color.FromArgb(52, 82, 125));
            var lblTipHeader = CreateBubbleHeader("💡 GRAMMAR TIP", Color.FromArgb(96, 165, 250));
            lblGrammarTip = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(219, 234, 254),
                Margin = new Padding(0)
            };
            pnlTipBubble.Controls.Add(lblTipHeader);
            pnlTipBubble.Controls.Add(lblGrammarTip);
            flpContent.Controls.Add(pnlTipBubble);

            // 7. Example 1 Bubble (Emerald Green Tint)
            pnlExample1Bubble = CreateBubbleCard(Color.FromArgb(22, 40, 34), Color.FromArgb(42, 82, 65));
            var lblEx1Header = CreateBubbleHeader("🇩🇪 EXAMPLE 1 (EVERYDAY)", Color.FromArgb(52, 211, 153));
            lblExample1 = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(255, 255, 255)
            };
            lblExampleTrans1 = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(167, 243, 208),
                Margin = new Padding(0)
            };
            pnlExample1Bubble.Controls.Add(lblEx1Header);
            pnlExample1Bubble.Controls.Add(lblExample1);
            pnlExample1Bubble.Controls.Add(lblExampleTrans1);
            flpContent.Controls.Add(pnlExample1Bubble);

            // 8. Example 2 Bubble (Mauve / Plum Tint)
            pnlExample2Bubble = CreateBubbleCard(Color.FromArgb(42, 30, 46), Color.FromArgb(85, 55, 95));
            var lblEx2Header = CreateBubbleHeader("🇩🇪 EXAMPLE 2 (FORMAL / DISTINCT)", Color.FromArgb(216, 180, 254));
            lblExample2 = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(255, 255, 255)
            };
            lblExampleTrans2 = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(233, 213, 255),
                Margin = new Padding(0)
            };
            pnlExample2Bubble.Controls.Add(lblEx2Header);
            pnlExample2Bubble.Controls.Add(lblExample2);
            pnlExample2Bubble.Controls.Add(lblExampleTrans2);
            flpContent.Controls.Add(pnlExample2Bubble);

            // 9. Actions Row (Copy Button & Toast)
            flpActions = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.Transparent
            };

            btnCopy = new Button
            {
                Text = "Copy Translation (Enter)",
                ForeColor = Color.FromArgb(240, 240, 245),
                BackColor = Color.FromArgb(44, 46, 54),
                FlatStyle = FlatStyle.Flat,
                AutoSize = true,
                Cursor = Cursors.Hand
            };
            btnCopy.FlatAppearance.BorderColor = Color.FromArgb(68, 72, 84);
            btnCopy.FlatAppearance.MouseOverBackColor = Color.FromArgb(58, 62, 74);
            btnCopy.Click += (s, e) => CopyCurrentTranslation();

            lblToast = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(74, 222, 128),
                Text = ""
            };

            flpActions.Controls.Add(btnCopy);
            flpActions.Controls.Add(lblToast);
            flpContent.Controls.Add(flpActions);

            pnlResultsWrapper.Controls.Add(flpContent);

            // ==========================================
            // SEAMLESS IN-PALETTE HISTORY VIEW (DARK THEMED)
            // ==========================================
            pnlHistoryWrapper = new Panel
            {
                BackColor = Color.FromArgb(24, 25, 28),
                Visible = false
            };

            pnlHistHeader = new Panel
            {
                Dock = DockStyle.Top,
                BackColor = Color.Transparent
            };

            lblHistTitle = new Label
            {
                Text = "RECENT TRANSLATIONS",
                ForeColor = Color.FromArgb(148, 163, 184),
                AutoSize = true
            };

            lblHistHint = new Label
            {
                Text = "Press Tab or Esc to return",
                ForeColor = Color.FromArgb(100, 116, 139),
                AutoSize = true
            };

            pnlHistHeader.Controls.Add(lblHistTitle);
            pnlHistHeader.Controls.Add(lblHistHint);

            flpHistoryList = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                BackColor = Color.Transparent
            };
            SetWindowTheme(flpHistoryList.Handle, "DarkMode_Explorer", null);

            pnlHistoryWrapper.Controls.Add(flpHistoryList);
            pnlHistoryWrapper.Controls.Add(pnlHistHeader);

            // Add controls to form
            this.Controls.Add(txtInput);
            this.Controls.Add(btnHistory);
            this.Controls.Add(prgLoading);
            this.Controls.Add(pnlResultsWrapper);
            this.Controls.Add(pnlHistoryWrapper);

            this.Paint += PaletteForm_Paint;

            this.Activated += (s, e) => { hasBeenFocused = true; };
            this.Deactivate += (s, e) =>
            {
                if (hasBeenFocused && !isSummoning && !isOpeningModal)
                {
                    HidePalette();
                }
            };

            ApplyDpiLayout(this.dpiScale, Screen.FromPoint(Cursor.Position));
        }

        private void ApplyDpiLayout(float scale, Screen activeScreen)
        {
            if (scale < 0.75f) scale = 1.0f;
            this.dpiScale = scale;

            Rectangle workArea = (activeScreen != null) ? activeScreen.WorkingArea : Screen.PrimaryScreen.WorkingArea;
            int maxAllowedW = (int)(workArea.Width * 0.88);
            this.formWidth = Math.Min(S(660), maxAllowedW);
            this.collapsedHeight = S(66);

            int sbw = Math.Max(S(17), SystemInformation.VerticalScrollBarWidth);
            this.contentWidth = Math.Max(S(320), this.formWidth - S(34) - sbw);

            this.SuspendLayout();

            this.Width = formWidth;

            // Top bar
            txtInput.Location = new Point(S(20), S(14));
            txtInput.Size = new Size(formWidth - S(72), S(38));
            txtInput.Font = F("Segoe UI", 13.5f, FontStyle.Regular);

            btnHistory.Location = new Point(formWidth - S(46), S(17));
            btnHistory.Size = new Size(S(32), S(32));

            prgLoading.Location = new Point(S(14), S(61));
            prgLoading.Size = new Size(formWidth - S(28), Math.Max(2, S(2)));

            // Results container
            pnlResultsWrapper.Location = new Point(S(12), S(65));
            pnlResultsWrapper.Width = formWidth - S(24);
            flpContent.Padding = SP(4, 2, 4, 12);

            // Title row
            pnlTitleRow.Width = contentWidth;
            pnlTitleRow.Height = S(64);
            pnlTitleRow.Margin = SP(0, 0, 0, 8);

            flpPrimaryWord.Location = new Point(S(2), S(2));
            flpPrimaryWord.MaximumSize = new Size(Math.Max(S(180), contentWidth - S(105)), 0);
            flpPrimaryWord.Padding = SP(0, 0, 4, 10);

            lblArticleWord.Font = F("Segoe UI", 18f, FontStyle.Bold);
            lblArticleWord.Padding = SP(0, 0, 0, 6);
            lblArticleWord.Margin = SP(0, 0, 4, 0);

            lblMainWord.MaximumSize = new Size(Math.Max(S(180), contentWidth - S(110)), 0);
            lblMainWord.Font = F("Segoe UI", 18f, FontStyle.Bold);
            lblMainWord.Padding = SP(0, 0, 0, 6);
            lblMainWord.Margin = new Padding(0);

            lblDirectionBadge.Font = F("Segoe UI", 8.5f, FontStyle.Bold);
            lblDirectionBadge.Padding = SP(8, 4, 8, 4);

            // Badges
            flpBadgesCard.Margin = SP(0, 2, 0, 8);
            flpBadgesCard.MaximumSize = new Size(contentWidth, 0);
            foreach (var badge in new[] { lblGenderBadge, lblPosBadge, lblPluralBadge })
            {
                badge.Font = F("Segoe UI", 8.5f, FontStyle.Bold);
                badge.Padding = SP(8, 4, 8, 4);
                badge.Margin = SP(0, 0, 8, 4);
            }

            // Bubble cards & headers
            foreach (var b in allBubbles)
            {
                b.Width = contentWidth;
                b.MinimumSize = new Size(contentWidth, 0);
                b.MaximumSize = new Size(contentWidth, 0);
                b.Padding = SP(12, 8, 12, 10);
                b.Margin = SP(0, 0, 0, 8);
            }
            foreach (var h in allBubbleHeaders)
            {
                h.Font = F("Segoe UI", 8.5f, FontStyle.Bold);
                h.Margin = SP(0, 0, 0, 4);
            }

            int bodyMaxW = Math.Max(S(200), contentWidth - S(28));
            lblVerbForms.MaximumSize = new Size(bodyMaxW, 0);
            lblVerbForms.Font = F("Segoe UI", 9.5f, FontStyle.Regular);

            lblGovernance.MaximumSize = new Size(bodyMaxW, 0);
            lblGovernance.Font = F("Segoe UI", 9.5f, FontStyle.Italic);

            lblAlternatives.MaximumSize = new Size(bodyMaxW, 0);
            lblAlternatives.Font = F("Segoe UI", 9.5f, FontStyle.Regular);

            lblGrammarTip.MaximumSize = new Size(bodyMaxW, 0);
            lblGrammarTip.Font = F("Segoe UI", 9.5f, FontStyle.Regular);

            lblExample1.MaximumSize = new Size(bodyMaxW, 0);
            lblExample1.Font = F("Segoe UI Semibold", 10f, FontStyle.Bold);
            lblExample1.Margin = SP(0, 0, 0, 3);

            lblExampleTrans1.MaximumSize = new Size(bodyMaxW, 0);
            lblExampleTrans1.Font = F("Segoe UI", 9.5f, FontStyle.Italic);

            lblExample2.MaximumSize = new Size(bodyMaxW, 0);
            lblExample2.Font = F("Segoe UI Semibold", 10f, FontStyle.Bold);
            lblExample2.Margin = SP(0, 0, 0, 3);

            lblExampleTrans2.MaximumSize = new Size(bodyMaxW, 0);
            lblExampleTrans2.Font = F("Segoe UI", 9.5f, FontStyle.Italic);

            // Actions row
            flpActions.Margin = SP(0, 4, 0, 4);
            btnCopy.Font = F("Segoe UI", 9f, FontStyle.Regular);
            btnCopy.Padding = SP(12, 4, 12, 4);
            btnCopy.MinimumSize = new Size(0, S(34));
            btnCopy.Height = S(34);

            lblToast.Font = F("Segoe UI", 9f, FontStyle.Regular);
            lblToast.Margin = SP(12, 7, 0, 0);

            // History view
            pnlHistoryWrapper.Location = new Point(S(12), S(65));
            pnlHistoryWrapper.Width = formWidth - S(24);
            pnlHistHeader.Height = S(28);
            lblHistTitle.Font = F("Segoe UI", 8.5f, FontStyle.Bold);
            lblHistTitle.Location = new Point(S(4), S(4));
            lblHistHint.Font = F("Segoe UI", 8f, FontStyle.Italic);
            lblHistHint.Location = new Point(Math.Max(S(180), pnlHistoryWrapper.Width - lblHistHint.PreferredWidth - S(8)), S(4));
            flpHistoryList.Padding = SP(2, 2, 2, 2);

            if (!pnlResultsWrapper.Visible && !pnlHistoryWrapper.Visible)
            {
                this.Height = collapsedHeight;
            }

            this.Location = new Point(
                workArea.Left + (workArea.Width - this.Width) / 2,
                workArea.Top + (int)(workArea.Height * 0.14)
            );

            this.ResumeLayout(true);

            if (pnlResultsWrapper.Visible && currentResult != null)
            {
                RenderResult(currentResult);
            }
            else if (pnlHistoryWrapper.Visible)
            {
                OpenHistoryView();
            }
            else
            {
                ApplyRoundedCorners();
                this.Invalidate();
            }
        }

        public static string FormatGermanWithArticle(string trans, string art)
        {
            string clean = (trans ?? "").Trim();
            string cleanArt = (art ?? "").Trim();

            if (!string.IsNullOrEmpty(cleanArt))
            {
                string[] commonArticles = new[] { "der ", "die ", "das ", "ein ", "eine ", "einen ", "einem ", "einer ", "eines ", "den ", "dem ", "des " };
                foreach (var a in commonArticles)
                {
                    if (clean.StartsWith(a, StringComparison.OrdinalIgnoreCase))
                    {
                        clean = clean.Substring(a.Length).Trim();
                        break;
                    }
                }
                return cleanArt + " " + clean;
            }
            return clean;
        }

        private FlowLayoutPanel CreateBubbleCard(Color bg, Color border)
        {
            var pnl = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = bg,
                Visible = false
            };
            pnl.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                int rad = Math.Max(4, S(6));
                using (var path = GetRoundedRectPath(new Rectangle(0, 0, pnl.Width - 1, pnl.Height - 1), rad))
                using (var pen = new Pen(border, 1.2f * dpiScale))
                {
                    e.Graphics.DrawPath(pen, path);
                }
            };
            allBubbles.Add(pnl);
            return pnl;
        }

        private Label CreateBubbleHeader(string text, Color fore)
        {
            var lbl = new Label
            {
                Text = text,
                ForeColor = fore,
                AutoSize = true
            };
            allBubbleHeaders.Add(lbl);
            return lbl;
        }

        private Label CreatePillBadge()
        {
            var lbl = new Label
            {
                AutoSize = true,
                ForeColor = Color.White,
                BackColor = Color.FromArgb(50, 52, 60),
                Visible = false
            };
            return lbl;
        }

        private void ApplyRoundedCorners()
        {
            try
            {
                int preference = DWMWCP_ROUND;
                DwmSetWindowAttribute(this.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
            }
            catch { }

            try
            {
                int r = Math.Max(12, S(16));
                IntPtr hRgn = CreateRoundRectRgn(0, 0, this.Width + 1, this.Height + 1, r, r);
                this.Region = Region.FromHrgn(hRgn);
                DeleteObject(hRgn);
            }
            catch { }
        }

        private void PaletteForm_Paint(object sender, PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int rad = Math.Max(6, S(8));
            using (var path = GetRoundedRectPath(new Rectangle(0, 0, this.Width - 1, this.Height - 1), rad))
            using (var pen = new Pen(Color.FromArgb(52, 55, 64), 1.2f * dpiScale))
            {
                e.Graphics.DrawPath(pen, path);
            }
        }

        private GraphicsPath GetRoundedRectPath(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int diameter = radius * 2;
            path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
            path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
            path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Silently close on Escape with ZERO windows chime sound
            if (keyData == Keys.Escape)
            {
                if (pnlHistoryWrapper != null && pnlHistoryWrapper.Visible)
                {
                    CloseHistoryView();
                }
                else
                {
                    HidePalette();
                }
                return true;
            }

            // Tab key opens or toggles the in-palette History View
            if (keyData == Keys.Tab)
            {
                ToggleHistoryView();
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        public void Summon()
        {
            hasBeenFocused = false;
            isSummoning = true;

            // Detect current active monitor and DPI (handles monitor switches & 100%..300% scaling!)
            try
            {
                Point cur = Cursor.Position;
                Screen activeScreen = Screen.FromPoint(cur);
                float currentScale = DpiHelper.GetScaleForPoint(cur);
                if (Math.Abs(currentScale - this.dpiScale) > 0.02f)
                {
                    ApplyDpiLayout(currentScale, activeScreen);
                }
                else
                {
                    Rectangle wa = activeScreen.WorkingArea;
                    this.Location = new Point(
                        wa.Left + (wa.Width - this.Width) / 2,
                        wa.Top + (int)(wa.Height * 0.14)
                    );
                }
            }
            catch { }

            try
            {
                IntPtr foreWnd = GetForegroundWindow();
                uint foreThread = GetWindowThreadProcessId(foreWnd, IntPtr.Zero);
                uint appThread = GetCurrentThreadId();

                if (foreThread != 0 && foreThread != appThread)
                {
                    AttachThreadInput(appThread, foreThread, true);
                    ShowWindow(this.Handle, SW_RESTORE);
                    BringWindowToTop(this.Handle);
                    SetForegroundWindow(this.Handle);
                    this.Activate();
                    AttachThreadInput(appThread, foreThread, false);
                }
                else
                {
                    ShowWindow(this.Handle, SW_RESTORE);
                    BringWindowToTop(this.Handle);
                    SetForegroundWindow(this.Handle);
                    this.Activate();
                }
            }
            catch { }

            this.Show();
            this.WindowState = FormWindowState.Normal;
            this.BringToFront();
            ApplyRoundedCorners();

            txtInput.Focus();
            txtInput.SelectAll();

            var timer = new System.Windows.Forms.Timer { Interval = 350 };
            timer.Tick += (s, e) =>
            {
                isSummoning = false;
                timer.Stop();
                timer.Dispose();
            };
            timer.Start();
        }

        public event Action<PaletteConfig> ConfigUpdated;

        public void SetConfig(PaletteConfig cfg)
        {
            this.config = cfg;
        }

        public void ForceHide()
        {
            if (pnlHistoryWrapper.Visible) CloseHistoryView();
            this.Hide();
        }

        public void HidePalette()
        {
            if (isSummoning || isOpeningModal) return;
            if (pnlHistoryWrapper.Visible)
            {
                CloseHistoryView();
            }
            this.Hide();
            GeminiTranslator.TrimMemory();
        }

        public void CollapseResults()
        {
            pnlResultsWrapper.Visible = false;
            pnlHistoryWrapper.Visible = false;
            this.Height = collapsedHeight;
            currentResult = null;
            lblToast.Text = "";
            btnCopy.Text = "Copy Translation (Enter)";
            ApplyRoundedCorners();
        }

        private void ExpandResults()
        {
            pnlHistoryWrapper.Visible = false;
            pnlResultsWrapper.Visible = true;
            flpContent.PerformLayout();

            // Dynamic generous height for title row & pinned direction badge
            pnlTitleRow.Width = contentWidth;
            pnlTitleRow.Height = Math.Max(S(56), flpPrimaryWord.Height + S(10));
            lblDirectionBadge.Location = new Point(pnlTitleRow.Width - lblDirectionBadge.Width - S(4), S(8));

            int preferredContentHeight = flpContent.PreferredSize.Height;
            Screen scr = Screen.FromControl(this);
            int maxScreenHeight = (int)(scr.WorkingArea.Height * 0.78);

            int targetResultsHeight = Math.Min(preferredContentHeight + S(10), maxScreenHeight - collapsedHeight - S(24));
            pnlResultsWrapper.Height = Math.Max(S(70), targetResultsHeight);
            this.Height = collapsedHeight + pnlResultsWrapper.Height + S(8);
            ApplyRoundedCorners();
            this.Invalidate();
        }

        private void TxtInput_TextChanged(object sender, EventArgs e)
        {
            string current = txtInput.Text.Trim();
            if (prefetchTimer != null)
            {
                prefetchTimer.Stop();
                if (current.Length >= 2) prefetchTimer.Start();
            }

            if (string.IsNullOrEmpty(current))
            {
                CancelActiveRequest();
                CollapseResults();
            }
            else if (currentResult != null && !string.Equals(current, lastTranslatedQuery, StringComparison.OrdinalIgnoreCase))
            {
                btnCopy.Text = "Translate (Enter)";
            }
            else if (currentResult != null)
            {
                btnCopy.Text = "Copy Translation (Enter)";
            }
        }

        private void CancelActiveRequest()
        {
            activeRequestSeq++;
            try
            {
                if (activeCts != null)
                {
                    activeCts.Cancel();
                    activeCts.Dispose();
                    activeCts = null;
                }
            }
            catch { }
        }

        private void TxtInput_KeyDown(object sender, KeyEventArgs e)
        {
            // Esc key (Silent escape, suppressing key press so NO windows error sound plays!)
            if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                if (pnlHistoryWrapper.Visible)
                {
                    CloseHistoryView();
                }
                else
                {
                    HidePalette();
                }
                return;
            }

            // Down Arrow when in history view or to open history
            if (e.KeyCode == Keys.Down)
            {
                if (!pnlHistoryWrapper.Visible)
                {
                    e.Handled = true;
                    ToggleHistoryView();
                    return;
                }
                else if (flpHistoryList.Controls.Count > 0)
                {
                    e.Handled = true;
                    NavigateHistory(1);
                    return;
                }
            }

            // Up Arrow in history view
            if (e.KeyCode == Keys.Up && pnlHistoryWrapper.Visible && flpHistoryList.Controls.Count > 0)
            {
                e.Handled = true;
                NavigateHistory(-1);
                return;
            }

            // Ctrl + Backspace
            if (e.Control && e.KeyCode == Keys.Back)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                HandleCtrlBackspace();
                return;
            }

            // Enter key
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;

                if (pnlHistoryWrapper.Visible && historySelectedIndex >= 0 && historySelectedIndex < flpHistoryList.Controls.Count)
                {
                    var selectedRow = flpHistoryList.Controls[historySelectedIndex] as HistoryRowControl;
                    if (selectedRow != null)
                    {
                        LoadFromHistory(selectedRow.Result);
                        return;
                    }
                }

                string currentQuery = txtInput.Text.Trim();
                if (pnlResultsWrapper.Visible && currentResult != null && 
                    string.Equals(currentQuery, lastTranslatedQuery, StringComparison.OrdinalIgnoreCase))
                {
                    CopyCurrentTranslation();
                }
                else
                {
                    PerformTranslation();
                }
                return;
            }

            // Ctrl + S Settings shortcut
            if (e.Control && e.KeyCode == Keys.S)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                OpenSettings();
                return;
            }
        }

        private void HandleCtrlBackspace()
        {
            int selStart = txtInput.SelectionStart;
            int selLen = txtInput.SelectionLength;

            if (selLen > 0)
            {
                txtInput.SelectedText = "";
                return;
            }

            if (selStart <= 0) return;

            string text = txtInput.Text;
            int i = selStart - 1;

            while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
            while (i >= 0 && !char.IsWhiteSpace(text[i])) i--;

            int deleteFrom = i + 1;
            int count = selStart - deleteFrom;

            if (count > 0)
            {
                txtInput.Text = text.Remove(deleteFrom, count);
                txtInput.SelectionStart = deleteFrom;
                txtInput.SelectionLength = 0;
            }
        }

        // ==========================================
        // HISTORY VIEW TOGGLING & NAVIGATION
        // ==========================================
        public void ToggleHistoryView()
        {
            if (pnlHistoryWrapper.Visible)
            {
                CloseHistoryView();
            }
            else
            {
                OpenHistoryView();
            }
        }

        private void OpenHistoryView()
        {
            pnlResultsWrapper.Visible = false;
            flpHistoryList.Controls.Clear();
            historySelectedIndex = -1;

            var recent = LocalHistoryManager.GetRecentTranslations(20);

            if (recent.Count == 0)
            {
                var lblEmpty = new Label
                {
                    Text = "No translation history yet. Enter a word or phrase to translate!",
                    Font = F("Segoe UI", 9.5f, FontStyle.Italic),
                    ForeColor = Color.FromArgb(148, 163, 184),
                    Padding = SP(12, 12, 12, 12),
                    AutoSize = true
                };
                flpHistoryList.Controls.Add(lblEmpty);
            }
            else
            {
                for (int i = 0; i < recent.Count; i++)
                {
                    var r = recent[i];
                    var row = new HistoryRowControl(r, i, contentWidth, dpiScale);
                    row.RowClicked += (selectedResult) =>
                    {
                        LoadFromHistory(selectedResult);
                    };
                    flpHistoryList.Controls.Add(row);
                }
            }

            pnlHistoryWrapper.Visible = true;
            lblHistHint.Location = new Point(Math.Max(S(180), pnlHistoryWrapper.Width - lblHistHint.PreferredWidth - S(8)), S(4));
            int targetHeight = Math.Min(S(400), Math.Max(S(120), (recent.Count * S(48)) + S(40)));
            pnlHistoryWrapper.Height = targetHeight;
            this.Height = collapsedHeight + targetHeight + S(8);
            ApplyRoundedCorners();
            this.Invalidate();
        }

        private void CloseHistoryView()
        {
            pnlHistoryWrapper.Visible = false;
            if (currentResult != null)
            {
                ExpandResults();
            }
            else
            {
                this.Height = collapsedHeight;
                ApplyRoundedCorners();
            }
        }

        private void NavigateHistory(int delta)
        {
            if (flpHistoryList.Controls.Count == 0) return;

            int prev = historySelectedIndex;
            historySelectedIndex += delta;
            if (historySelectedIndex < 0) historySelectedIndex = flpHistoryList.Controls.Count - 1;
            if (historySelectedIndex >= flpHistoryList.Controls.Count) historySelectedIndex = 0;

            if (prev >= 0 && prev < flpHistoryList.Controls.Count)
            {
                var rowPrev = flpHistoryList.Controls[prev] as HistoryRowControl;
                if (rowPrev != null) rowPrev.SetSelected(false);
            }

            var rowNew = flpHistoryList.Controls[historySelectedIndex] as HistoryRowControl;
            if (rowNew != null)
            {
                rowNew.SetSelected(true);
                flpHistoryList.ScrollControlIntoView(rowNew);
            }
        }

        private void LoadFromHistory(TranslationResult res)
        {
            if (res == null) return;
            pnlHistoryWrapper.Visible = false;
            txtInput.Text = res.Input;
            lastTranslatedQuery = res.Input;
            RenderResult(res);
            txtInput.Focus();
            txtInput.SelectAll();
        }

        private void RenderPartialPrimary(string lang, string art, string translation)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;
            try
            {
                bool isDe = (lang == "de");
                lblDirectionBadge.Text = isDe ? "DE → EN" : "EN → DE";

                string cleanTrans = (translation ?? "").Trim();
                art = (art ?? "").Trim();
                if (!string.IsNullOrEmpty(art))
                {
                    string[] artList = new[] { "der ", "die ", "das ", "ein ", "eine ", "einen ", "einem ", "einer ", "eines ", "den ", "dem ", "des " };
                    foreach (var a in artList)
                    {
                        if (cleanTrans.StartsWith(a, StringComparison.OrdinalIgnoreCase))
                        {
                            cleanTrans = cleanTrans.Substring(a.Length).Trim();
                            break;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(art))
                {
                    lblArticleWord.Text = art;
                    lblArticleWord.Visible = true;
                    if (art.Equals("der", StringComparison.OrdinalIgnoreCase))
                        lblArticleWord.ForeColor = Color.FromArgb(96, 165, 250);
                    else if (art.Equals("die", StringComparison.OrdinalIgnoreCase))
                        lblArticleWord.ForeColor = Color.FromArgb(248, 113, 113);
                    else if (art.Equals("das", StringComparison.OrdinalIgnoreCase))
                        lblArticleWord.ForeColor = Color.FromArgb(74, 222, 128);
                    else
                        lblArticleWord.ForeColor = Color.FromArgb(192, 132, 252);
                }
                else
                {
                    lblArticleWord.Visible = false;
                }

                if (cleanTrans.Length > 45)
                    lblMainWord.Font = F("Segoe UI Semibold", 13.5f, FontStyle.Bold);
                else if (cleanTrans.Length > 28)
                    lblMainWord.Font = F("Segoe UI", 15.5f, FontStyle.Bold);
                else
                    lblMainWord.Font = F("Segoe UI", 18f, FontStyle.Bold);

                lblMainWord.Text = cleanTrans;

                pnlHistoryWrapper.Visible = false;
                pnlResultsWrapper.Visible = true;
                pnlTitleRow.Width = contentWidth;
                pnlTitleRow.Height = Math.Max(S(56), flpPrimaryWord.Height + S(10));
                lblDirectionBadge.Location = new Point(pnlTitleRow.Width - lblDirectionBadge.Width - S(4), S(8));

                pnlResultsWrapper.Height = Math.Max(S(70), pnlTitleRow.Height + S(12));
                this.Height = collapsedHeight + pnlResultsWrapper.Height + S(8);
                ApplyRoundedCorners();
                this.Invalidate();
            }
            catch { }
        }

        private void PerformTranslation()
        {
            string query = txtInput.Text.Trim();
            if (string.IsNullOrEmpty(query)) return;

            if (prefetchTimer != null) prefetchTimer.Stop();
            CancelActiveRequest();

            int reqSeq = activeRequestSeq;
            activeCts = new CancellationTokenSource();
            var ct = activeCts.Token;

            lastTranslatedQuery = query;
            lblToast.ForeColor = Color.FromArgb(56, 189, 248);
            lblToast.Text = "";

            // TIER 0a: Full AI Memory Cache hit (0 ms!)
            var fullCached = GeminiTranslator.CheckFullCache(query);
            if (fullCached != null)
            {
                RenderResult(fullCached);
                prgLoading.Visible = false;
                btnCopy.Text = "Copy Translation (Enter)";
                LocalHistoryManager.Append(fullCached);
                return;
            }

            // TIER 0b: Instant SQLite dictionary OR 250ms speculative prefetch hit (0 - 0.5 ms!)
            TranslationResult instantPreview = GeminiTranslator.CheckOfflineDict(query);
            if (instantPreview == null)
            {
                instantPreview = FastNmtTranslator.GetSpeculative(query);
            }

            bool geminiStreamStarted = false;
            bool hasPreview = (instantPreview != null);

            if (hasPreview)
            {
                RenderResult(instantPreview);
                btnCopy.Text = "Copy Translation (Enter)";
                lblToast.ForeColor = Color.FromArgb(56, 189, 248);
                lblToast.Text = "⚡ Instant · enriching...";
                prgLoading.Visible = true;
            }
            else
            {
                prgLoading.Visible = true;
            }

            // Keep txtInput ENABLED so user can immediately type/cancel without lag!

            // TIER 1: Parallel Warm NMT Fast-Track (35 - 80 ms) if no Tier 0 preview was already ready
            if (!hasPreview)
            {
                Task.Factory.StartNew(() =>
                {
                    var nmtRes = FastNmtTranslator.TranslateFast(query, ct);
                    if (nmtRes != null && !ct.IsCancellationRequested)
                    {
                        try
                        {
                            this.BeginInvoke(new Action(() =>
                            {
                                if (reqSeq != activeRequestSeq || geminiStreamStarted) return;
                                instantPreview = nmtRes;
                                hasPreview = true;
                                RenderResult(nmtRes);
                                btnCopy.Text = "Copy Translation (Enter)";
                                lblToast.ForeColor = Color.FromArgb(56, 189, 248);
                                lblToast.Text = "⚡ Instant · enriching...";
                            }));
                        }
                        catch { }
                    }
                });
            }

            // TIER 2: Parallel Hedged Streaming Gemini (315 - 680 ms, progressive field-by-field!)
            Task.Factory.StartNew(() =>
            {
                string err;
                var res = GeminiTranslator.TranslateHedged(query, config, instantPreview, (progressiveRes) =>
                {
                    if (ct.IsCancellationRequested) return;
                    try
                    {
                        this.BeginInvoke(new Action(() =>
                        {
                            if (reqSeq != activeRequestSeq) return;
                            geminiStreamStarted = true;
                            RenderResult(progressiveRes);
                            btnCopy.Text = "Copy Translation (Enter)";
                            lblToast.ForeColor = Color.FromArgb(56, 189, 248);
                            lblToast.Text = "⚡ Streaming...";
                        }));
                    }
                    catch { }
                }, ct, out err);

                if (ct.IsCancellationRequested) return;

                try
                {
                    this.BeginInvoke(new Action(() =>
                    {
                        if (reqSeq != activeRequestSeq) return;
                        prgLoading.Visible = false;

                        if (res != null)
                        {
                            lblToast.Text = "";
                            lblToast.ForeColor = Color.FromArgb(74, 222, 128);
                            RenderResult(res);
                            LocalHistoryManager.Append(res);
                            btnCopy.Text = "Copy Translation (Enter)";
                        }
                        else if (!hasPreview)
                        {
                            lblToast.Text = "";
                            MessageBox.Show(this, err ?? "Error translating.", "German Palette", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }
                        else
                        {
                            // Keep Tier 0/1 preview cleanly if offline or API failed
                            lblToast.Text = "";
                        }
                    }));
                }
                catch { }
            });
        }


        private void RenderResult(TranslationResult res)
        {
            currentResult = res;

            bool isDe = (res.DetectedLanguage == "de");
            lblDirectionBadge.Text = isDe ? "DE → EN" : "EN → DE";

            // Clean translation & article (never prepend German article to English DE->EN word; Gender badge still displays!)
            string cleanTrans = (res.Translation ?? "").Trim();
            string art = isDe ? "" : (res.Article ?? "").Trim();
            if (!string.IsNullOrEmpty(art))
            {
                string[] artList = new[] { "der ", "die ", "das ", "ein ", "eine ", "einen ", "einem ", "einer ", "eines ", "den ", "dem ", "des " };
                foreach (var a in artList)
                {
                    if (cleanTrans.StartsWith(a, StringComparison.OrdinalIgnoreCase))
                    {
                        cleanTrans = cleanTrans.Substring(a.Length).Trim();
                        break;
                    }
                }
            }
            if (!string.IsNullOrEmpty(res.Gender) && cleanTrans.Length > 0)
            {
                cleanTrans = char.ToUpper(cleanTrans[0]) + cleanTrans.Substring(1);
            }

            // GENDER-COLORED ARTICLE IN TITLE
            if (!string.IsNullOrEmpty(art))
            {
                lblArticleWord.Text = art;
                lblArticleWord.Visible = true;

                string gLow = (res.Gender ?? "").ToLowerInvariant();
                if (gLow.Contains("mask") || gLow.Contains("masc") || art.Equals("der", StringComparison.OrdinalIgnoreCase))
                    lblArticleWord.ForeColor = Color.FromArgb(96, 165, 250); // Vivid Masculine Blue
                else if (gLow.Contains("fem") || art.Equals("die", StringComparison.OrdinalIgnoreCase))
                    lblArticleWord.ForeColor = Color.FromArgb(248, 113, 113); // Vivid Feminine Red
                else if (gLow.Contains("neut") || art.Equals("das", StringComparison.OrdinalIgnoreCase))
                    lblArticleWord.ForeColor = Color.FromArgb(74, 222, 128); // Vivid Neuter Green
                else
                    lblArticleWord.ForeColor = Color.FromArgb(192, 132, 252); // Purple
            }
            else
            {
                lblArticleWord.Visible = false;
            }

            // Dynamic DPI-scaled font sizing for sentences vs single words
            if (cleanTrans.Length > 45)
            {
                lblMainWord.Font = F("Segoe UI Semibold", 13.5f, FontStyle.Bold);
            }
            else if (cleanTrans.Length > 28)
            {
                lblMainWord.Font = F("Segoe UI", 15.5f, FontStyle.Bold);
            }
            else
            {
                lblMainWord.Font = F("Segoe UI", 18f, FontStyle.Bold);
            }
            lblMainWord.Text = cleanTrans;

            // VIBRANT GENDER BADGES
            if (!string.IsNullOrEmpty(res.Gender))
            {
                string gLower = res.Gender.ToLowerInvariant();
                if (gLower.Contains("mask") || gLower.Contains("masc"))
                {
                    lblGenderBadge.BackColor = Color.FromArgb(29, 78, 216); // Royal Blue
                    lblGenderBadge.ForeColor = Color.White;
                    lblGenderBadge.Text = "DER • MASCULINE";
                }
                else if (gLower.Contains("fem"))
                {
                    lblGenderBadge.BackColor = Color.FromArgb(220, 38, 38); // Crimson Red
                    lblGenderBadge.ForeColor = Color.White;
                    lblGenderBadge.Text = "DIE • FEMININE";
                }
                else if (gLower.Contains("neut"))
                {
                    lblGenderBadge.BackColor = Color.FromArgb(21, 128, 61); // Emerald Green
                    lblGenderBadge.ForeColor = Color.White;
                    lblGenderBadge.Text = "DAS • NEUTER";
                }
                else
                {
                    lblGenderBadge.BackColor = Color.FromArgb(126, 34, 206); // Purple
                    lblGenderBadge.ForeColor = Color.White;
                    lblGenderBadge.Text = res.Gender.ToUpperInvariant();
                }
                lblGenderBadge.Visible = true;
            }
            else lblGenderBadge.Visible = false;

            // Part of speech badge
            if (!string.IsNullOrEmpty(res.PartOfSpeech))
            {
                string posLow = res.PartOfSpeech.ToLowerInvariant();
                if (posLow.Contains("verb"))
                {
                    lblPosBadge.BackColor = Color.FromArgb(67, 56, 202); // Indigo for Verbs
                    lblPosBadge.ForeColor = Color.White;
                }
                else if (posLow.Contains("adj"))
                {
                    lblPosBadge.BackColor = Color.FromArgb(180, 83, 9); // Amber for Adjectives
                    lblPosBadge.ForeColor = Color.White;
                }
                else
                {
                    lblPosBadge.BackColor = Color.FromArgb(51, 65, 85); // Slate
                    lblPosBadge.ForeColor = Color.FromArgb(241, 245, 249);
                }
                lblPosBadge.Text = res.PartOfSpeech.ToUpperInvariant();
                lblPosBadge.Visible = true;
            }
            else lblPosBadge.Visible = false;

            // Plural badge
            if (!string.IsNullOrEmpty(res.Plural))
            {
                lblPluralBadge.BackColor = Color.FromArgb(126, 34, 206); // Purple
                lblPluralBadge.ForeColor = Color.White;
                lblPluralBadge.Text = "PL: " + res.Plural;
                lblPluralBadge.Visible = true;
            }
            else lblPluralBadge.Visible = false;

            flpBadgesCard.Visible = lblGenderBadge.Visible || lblPosBadge.Visible || lblPluralBadge.Visible;

            // Conjugation Bubble
            if (!string.IsNullOrEmpty(res.VerbForms))
            {
                lblVerbForms.Text = res.VerbForms;
                pnlConjugationBubble.Visible = true;
            }
            else pnlConjugationBubble.Visible = false;

            // Usage & Case Bubble
            if (!string.IsNullOrEmpty(res.Governance))
            {
                lblGovernance.Text = res.Governance;
                pnlGovernanceBubble.Visible = true;
            }
            else pnlGovernanceBubble.Visible = false;

            // Synonyms Bubble
            if (!string.IsNullOrEmpty(res.Alternatives))
            {
                lblAlternatives.Text = res.Alternatives;
                pnlSynonymsBubble.Visible = true;
            }
            else pnlSynonymsBubble.Visible = false;

            // Grammar Tip Bubble
            if (!string.IsNullOrEmpty(res.GrammarTip))
            {
                lblGrammarTip.Text = res.GrammarTip;
                pnlTipBubble.Visible = true;
            }
            else pnlTipBubble.Visible = false;

            // Example 1 Bubble
            if (!string.IsNullOrEmpty(res.Example))
            {
                lblExample1.Text = res.Example;
                lblExampleTrans1.Text = res.ExampleTranslation ?? "";
                lblExampleTrans1.Visible = !string.IsNullOrEmpty(res.ExampleTranslation);
                pnlExample1Bubble.Visible = true;
            }
            else pnlExample1Bubble.Visible = false;

            // Example 2 Bubble
            if (!string.IsNullOrEmpty(res.Example2))
            {
                lblExample2.Text = res.Example2;
                lblExampleTrans2.Text = res.Example2Translation ?? "";
                lblExampleTrans2.Visible = !string.IsNullOrEmpty(res.Example2Translation);
                pnlExample2Bubble.Visible = true;
            }
            else pnlExample2Bubble.Visible = false;

            ExpandResults();
        }

        private void CopyCurrentTranslation()
        {
            if (currentResult != null && !string.IsNullOrEmpty(currentResult.Translation))
            {
                string toCopy = (string.IsNullOrEmpty(currentResult.Article) ? "" : currentResult.Article + " ") + currentResult.Translation;
                Clipboard.SetText(toCopy);
                lblToast.ForeColor = Color.FromArgb(74, 222, 128);
                lblToast.Text = "✓ Copied to Clipboard";
                btnCopy.Text = "✓ Copied!";

                var t = new System.Windows.Forms.Timer { Interval = 1600 };
                t.Tick += (s, e) =>
                {
                    btnCopy.Text = "Copy Translation (Enter)";
                    lblToast.Text = "";
                    t.Stop();
                    t.Dispose();
                };
                t.Start();
            }
        }

        public void OpenSettings()
        {
            isOpeningModal = true;
            try
            {
                using (var dlg = new SettingsForm(config, dpiScale))
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        this.config = dlg.UpdatedConfig;
                        if (ConfigUpdated != null) ConfigUpdated(this.config);
                    }
                }
            }
            finally
            {
                isOpeningModal = false;
            }
        }
    }

    // ==========================================
    // HISTORY ITEM ROW CONTROL (DPI-SCALED, NO HORIZONTAL SCROLLBAR!)
    // ==========================================
    public class HistoryRowControl : Panel
    {
        public TranslationResult Result { get; private set; }
        public int Index { get; private set; }
        public event Action<TranslationResult> RowClicked;

        private bool isHovered = false;
        private bool isSelected = false;
        private float dpiScale = 1.0f;

        public HistoryRowControl(TranslationResult res, int index, int rowWidth, float scale)
        {
            this.Result = res;
            this.Index = index;
            this.dpiScale = scale > 0.5f ? scale : 1.0f;

            this.Width = rowWidth;
            this.Height = DpiHelper.S(44, dpiScale);
            this.Margin = DpiHelper.SP(0, 0, 0, 4, dpiScale);
            this.BackColor = Color.FromArgb(30, 32, 40);
            this.Cursor = Cursors.Hand;
            this.DoubleBuffered = true;

            this.MouseEnter += (s, e) => { isHovered = true; Invalidate(); };
            this.MouseLeave += (s, e) => { isHovered = false; Invalidate(); };
            this.Click += (s, e) => { if (RowClicked != null) RowClicked(Result); };
        }

        public void SetSelected(bool sel)
        {
            isSelected = sel;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color bg = (isHovered || isSelected) ? Color.FromArgb(45, 50, 65) : Color.FromArgb(30, 32, 40);
            Color border = (isHovered || isSelected) ? Color.FromArgb(75, 88, 120) : Color.FromArgb(46, 50, 62);

            int rad = Math.Max(4, DpiHelper.S(6, dpiScale));
            using (var path = GetRowPath(new Rectangle(0, 0, Width - 1, Height - 1), rad))
            using (var brush = new SolidBrush(bg))
            using (var pen = new Pen(border, 1.2f * dpiScale))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }

            bool isDe = (Result.DetectedLanguage == "de");
            string enText = isDe ? Result.Translation : Result.Input;
            string art = (Result.Article ?? "").Trim();
            string baseDe = isDe ? Result.Input : Result.Translation;
            string deText = PaletteForm.FormatGermanWithArticle(baseDe, art);

            int pad = DpiHelper.S(14, dpiScale);
            int midGap = DpiHelper.S(24, dpiScale);
            int arrowW = DpiHelper.S(28, dpiScale);

            // Left: English
            using (var font = DpiHelper.CreateFont("Segoe UI Semibold", 9.5f, FontStyle.Bold, dpiScale))
            using (var brush = new SolidBrush(Color.FromArgb(248, 250, 252)))
            {
                var sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter };
                g.DrawString(enText, font, brush, new RectangleF(pad, 0, (Width / 2f) - midGap, Height), sf);
            }

            // Center arrow
            using (var font = DpiHelper.CreateFont("Segoe UI", 9f, FontStyle.Regular, dpiScale))
            using (var brush = new SolidBrush(Color.FromArgb(100, 116, 139)))
            {
                var sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Center };
                g.DrawString("→", font, brush, new RectangleF((Width / 2f) - (arrowW / 2f), 0, arrowW, Height), sf);
            }

            // Right: German (Color-coded by gender!)
            Color deColor = Color.FromArgb(241, 245, 249);
            string gLow = (Result.Gender ?? "").ToLowerInvariant();
            if (gLow.Contains("mask") || gLow.Contains("masc") || (!string.IsNullOrEmpty(art) && art.Equals("der", StringComparison.OrdinalIgnoreCase)))
                deColor = Color.FromArgb(96, 165, 250); // Blue
            else if (gLow.Contains("fem") || (!string.IsNullOrEmpty(art) && art.Equals("die", StringComparison.OrdinalIgnoreCase)))
                deColor = Color.FromArgb(248, 113, 113); // Red
            else if (gLow.Contains("neut") || (!string.IsNullOrEmpty(art) && art.Equals("das", StringComparison.OrdinalIgnoreCase)))
                deColor = Color.FromArgb(74, 222, 128); // Green
            else if (!string.IsNullOrEmpty(Result.PartOfSpeech) && Result.PartOfSpeech.ToLowerInvariant().Contains("verb"))
                deColor = Color.FromArgb(165, 180, 252); // Light Indigo

            using (var font = DpiHelper.CreateFont("Segoe UI", 10f, FontStyle.Bold, dpiScale))
            using (var brush = new SolidBrush(deColor))
            {
                var sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisCharacter };
                g.DrawString(deText, font, brush, new RectangleF((Width / 2f) + pad, 0, (Width / 2f) - (pad * 2), Height), sf);
            }
        }

        private GraphicsPath GetRowPath(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int diameter = radius * 2;
            path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
            path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
            path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    // ==========================================
    // PROOFING COMMAND PALETTE (ALT+SHIFT+M) - SAME SLEEK DESIGN, OWN HISTORY
    // ==========================================
    public class ProofingForm : Form
    {
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpdwProcessId);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("uxtheme.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        public static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

        private const int CS_DROPSHADOW = 0x00020000;
        private const int SW_RESTORE = 9;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= CS_DROPSHADOW;
                return cp;
            }
        }

        // Top Bar Controls
        private TextBox txtInput;
        private Label lblModeTag;
        private Button btnHistory;
        private ProgressBar prgLoading;

        // Content Views
        private Panel pnlResultsWrapper;
        private FlowLayoutPanel flpContent;
        private Panel pnlHistoryWrapper;
        private Panel pnlHistHeader;
        private Label lblHistTitle;
        private Label lblHistHint;
        private FlowLayoutPanel flpHistoryList;

        // Result Bubbles & Badges
        private Panel pnlTitleRow;
        private Label lblCorrectedText;
        private Label lblModeBadge;

        private FlowLayoutPanel flpBadgesCard;
        private Label lblStatusBadge;
        private Label lblCefrBadge;

        private FlowLayoutPanel pnlTranslationBubble;
        private Label lblTranslationText;

        private FlowLayoutPanel pnlCorrectionsBubble;
        private Label lblCorrectionsText;

        private FlowLayoutPanel pnlAdviceBubble;
        private Label lblAdviceText;

        private FlowLayoutPanel pnlNaturalBubble;
        private Label lblNaturalText;

        private List<FlowLayoutPanel> allBubbles = new List<FlowLayoutPanel>();
        private List<Label> allBubbleHeaders = new List<Label>();

        private FlowLayoutPanel flpActions;
        private Button btnCopy;
        private Label lblToast;

        private PaletteConfig config;
        private ProofingResult currentResult;
        private string lastProofedQuery = "";

        private bool isSummoning = false;
        private bool isOpeningModal = false;
        private bool hasBeenFocused = false;
        private int historySelectedIndex = -1;

        public event Action<PaletteConfig> ConfigUpdated;

        // Dynamic DPI-scaled dimensions (matching PaletteForm 1:1)
        private float dpiScale = 1.0f;
        private int formWidth = 660;
        private int collapsedHeight = 66;
        private int contentWidth = 609;

        private int S(int px) { return DpiHelper.S(px, dpiScale); }
        private Padding SP(int l, int t, int r, int b) { return DpiHelper.SP(l, t, r, b, dpiScale); }
        private Font F(string fam, float pt, FontStyle st = FontStyle.Regular) { return DpiHelper.CreateFont(fam, pt, st, dpiScale); }

        public ProofingForm(PaletteConfig cfg)
        {
            this.config = cfg;
            this.AutoScaleMode = AutoScaleMode.None;
            this.dpiScale = DpiHelper.GetScaleForPoint(Cursor.Position);
            InitializeComponent();
        }

        public void SetConfig(PaletteConfig cfg)
        {
            this.config = cfg;
        }

        private void InitializeComponent()
        {
            this.Text = "German Proofing Palette";
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.Manual;
            this.ShowInTaskbar = true;
            this.TopMost = true;
            try
            {
                string icoPath = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "app.ico");
                if (File.Exists(icoPath)) this.Icon = new Icon(icoPath);
            }
            catch { }
            this.DoubleBuffered = true;
            this.Opacity = 0.98;
            this.BackColor = Color.FromArgb(24, 25, 28);

            // Seamless Input Line
            txtInput = new TextBox
            {
                ForeColor = Color.FromArgb(248, 250, 252),
                BackColor = Color.FromArgb(24, 25, 28),
                BorderStyle = BorderStyle.None,
                Multiline = true,
                WordWrap = true
            };
            txtInput.KeyDown += TxtInput_KeyDown;
            txtInput.KeyPress += (s, e) =>
            {
                if (e.KeyChar == (char)Keys.Escape || (e.KeyChar == (char)Keys.Enter && (Control.ModifierKeys & Keys.Shift) == 0))
                {
                    e.Handled = true; // Completely silences native Windows error ding!
                }
            };
            txtInput.TextChanged += TxtInput_TextChanged;

            // Subtle "PROOFING" pill in the top bar right next to the history clock
            lblModeTag = new Label
            {
                Text = "PROOFING",
                AutoSize = true,
                ForeColor = Color.FromArgb(56, 189, 248),
                BackColor = Color.FromArgb(22, 42, 54),
                TextAlign = ContentAlignment.MiddleCenter
            };
            lblModeTag.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(42, 82, 108), Math.Max(1f, dpiScale)))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, lblModeTag.Width - 1, lblModeTag.Height - 1);
                }
            };

            // Anti-aliased Vector Clock Button on right
            btnHistory = new Button
            {
                BackColor = Color.Transparent,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btnHistory.FlatAppearance.BorderSize = 0;
            btnHistory.FlatAppearance.MouseOverBackColor = Color.FromArgb(45, 48, 58);
            btnHistory.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float sc = dpiScale;
                using (var pen = new Pen(Color.FromArgb(180, 190, 205), 1.8f * sc))
                {
                    g.DrawEllipse(pen, 7f * sc, 7f * sc, 17f * sc, 17f * sc);
                    g.DrawLine(pen, 15.5f * sc, 15.5f * sc, 15.5f * sc, 11f * sc);
                    g.DrawLine(pen, 15.5f * sc, 15.5f * sc, 19.5f * sc, 15.5f * sc);
                }
            };
            btnHistory.Click += (s, e) => ToggleHistoryView();

            var tip = new ToolTip();
            tip.SetToolTip(btnHistory, "Proofing History (Tab)");

            // Slim loading line
            prgLoading = new ProgressBar
            {
                Style = ProgressBarStyle.Marquee,
                Visible = false
            };

            // ==========================================
            // RESULTS VIEW CONTAINER
            // ==========================================
            pnlResultsWrapper = new Panel
            {
                BackColor = Color.FromArgb(24, 25, 28),
                Visible = false,
                AutoScroll = true
            };
            SetWindowTheme(pnlResultsWrapper.Handle, "DarkMode_Explorer", null);

            flpContent = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.Transparent
            };

            // 1. Header Row (Corrected German Text + PROOFING badge)
            pnlTitleRow = new Panel
            {
                BackColor = Color.Transparent
            };

            lblCorrectedText = new Label
            {
                AutoSize = true,
                ForeColor = Color.White
            };

            lblModeBadge = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(56, 189, 248),
                BackColor = Color.FromArgb(22, 42, 54),
                Text = "PROOFING"
            };
            lblModeBadge.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(42, 82, 108), Math.Max(1f, dpiScale)))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, lblModeBadge.Width - 1, lblModeBadge.Height - 1);
                }
            };

            pnlTitleRow.Controls.Add(lblCorrectedText);
            pnlTitleRow.Controls.Add(lblModeBadge);
            flpContent.Controls.Add(pnlTitleRow);

            // 2. Status & CEFR Badges Row
            flpBadgesCard = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.Transparent
            };

            lblStatusBadge = CreatePillBadge();
            lblCefrBadge = CreatePillBadge();

            flpBadgesCard.Controls.Add(lblStatusBadge);
            flpBadgesCard.Controls.Add(lblCefrBadge);
            flpContent.Controls.Add(flpBadgesCard);

            // 2b. English Meaning / Translation Bubble (Emerald Green Tint)
            pnlTranslationBubble = CreateBubbleCard(Color.FromArgb(22, 40, 34), Color.FromArgb(42, 82, 65));
            var lblTransHeader = CreateBubbleHeader("🇬🇧 ENGLISH TRANSLATION", Color.FromArgb(52, 211, 153));
            lblTranslationText = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(209, 250, 229),
                Margin = new Padding(0)
            };
            pnlTranslationBubble.Controls.Add(lblTransHeader);
            pnlTranslationBubble.Controls.Add(lblTranslationText);
            flpContent.Controls.Add(pnlTranslationBubble);

            // 3. Corrections Bubble (Warm Gold / Amber Tint)
            pnlCorrectionsBubble = CreateBubbleCard(Color.FromArgb(42, 36, 24), Color.FromArgb(90, 75, 45));
            var lblCorrHeader = CreateBubbleHeader("✎ CORRECTIONS & RULES", Color.FromArgb(251, 191, 36));
            lblCorrectionsText = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(254, 243, 199),
                Margin = new Padding(0)
            };
            pnlCorrectionsBubble.Controls.Add(lblCorrHeader);
            pnlCorrectionsBubble.Controls.Add(lblCorrectionsText);
            flpContent.Controls.Add(pnlCorrectionsBubble);

            // 4. Advice Bubble (Deep Sapphire / Indigo Tint)
            pnlAdviceBubble = CreateBubbleCard(Color.FromArgb(26, 38, 58), Color.FromArgb(52, 82, 125));
            var lblAdvHeader = CreateBubbleHeader("💡 ADVICE & GRAMMAR NOTE", Color.FromArgb(96, 165, 250));
            lblAdviceText = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(219, 234, 254),
                Margin = new Padding(0)
            };
            pnlAdviceBubble.Controls.Add(lblAdvHeader);
            pnlAdviceBubble.Controls.Add(lblAdviceText);
            flpContent.Controls.Add(pnlAdviceBubble);

            // 5. Natural / Native Alternative Bubble (Violet / Purple Tint)
            pnlNaturalBubble = CreateBubbleCard(Color.FromArgb(36, 30, 48), Color.FromArgb(78, 60, 105));
            var lblNatHeader = CreateBubbleHeader("✨ MORE NATURAL PHRASING", Color.FromArgb(192, 132, 252));
            lblNaturalText = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(243, 232, 255),
                Margin = new Padding(0)
            };
            pnlNaturalBubble.Controls.Add(lblNatHeader);
            pnlNaturalBubble.Controls.Add(lblNaturalText);
            flpContent.Controls.Add(pnlNaturalBubble);

            // 6. Actions Row (Copy Button & Toast)
            flpActions = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.Transparent
            };

            btnCopy = new Button
            {
                Text = "Copy Corrected Text (Enter)",
                ForeColor = Color.FromArgb(240, 240, 245),
                BackColor = Color.FromArgb(44, 46, 54),
                FlatStyle = FlatStyle.Flat,
                AutoSize = true,
                Cursor = Cursors.Hand
            };
            btnCopy.FlatAppearance.BorderColor = Color.FromArgb(68, 72, 84);
            btnCopy.FlatAppearance.MouseOverBackColor = Color.FromArgb(58, 62, 74);
            btnCopy.Click += (s, e) => CopyCurrentCorrection();

            lblToast = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(74, 222, 128),
                Text = ""
            };

            flpActions.Controls.Add(btnCopy);
            flpActions.Controls.Add(lblToast);
            flpContent.Controls.Add(flpActions);

            pnlResultsWrapper.Controls.Add(flpContent);

            // ==========================================
            // SEAMLESS IN-PALETTE PROOFING HISTORY VIEW
            // ==========================================
            pnlHistoryWrapper = new Panel
            {
                BackColor = Color.FromArgb(24, 25, 28),
                Visible = false
            };

            pnlHistHeader = new Panel
            {
                Dock = DockStyle.Top,
                BackColor = Color.Transparent
            };

            lblHistTitle = new Label
            {
                Text = "RECENT PROOFINGS",
                ForeColor = Color.FromArgb(148, 163, 184),
                AutoSize = true
            };

            lblHistHint = new Label
            {
                Text = "Press Tab or Esc to return",
                ForeColor = Color.FromArgb(100, 116, 139),
                AutoSize = true
            };

            pnlHistHeader.Controls.Add(lblHistTitle);
            pnlHistHeader.Controls.Add(lblHistHint);

            flpHistoryList = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                BackColor = Color.Transparent
            };
            SetWindowTheme(flpHistoryList.Handle, "DarkMode_Explorer", null);

            pnlHistoryWrapper.Controls.Add(flpHistoryList);
            pnlHistoryWrapper.Controls.Add(pnlHistHeader);

            // Add controls to form
            this.Controls.Add(txtInput);
            this.Controls.Add(lblModeTag);
            this.Controls.Add(btnHistory);
            this.Controls.Add(prgLoading);
            this.Controls.Add(pnlResultsWrapper);
            this.Controls.Add(pnlHistoryWrapper);

            this.Paint += ProofingForm_Paint;

            this.Activated += (s, e) => { hasBeenFocused = true; };
            this.Deactivate += (s, e) =>
            {
                if (hasBeenFocused && !isSummoning && !isOpeningModal)
                {
                    HidePalette();
                }
            };

            ApplyDpiLayout(this.dpiScale, Screen.FromPoint(Cursor.Position));
        }

        private void ApplyDpiLayout(float scale, Screen activeScreen)
        {
            if (scale < 0.75f) scale = 1.0f;
            this.dpiScale = scale;

            Rectangle workArea = (activeScreen != null) ? activeScreen.WorkingArea : Screen.PrimaryScreen.WorkingArea;
            int maxAllowedW = (int)(workArea.Width * 0.88);
            this.formWidth = Math.Min(S(660), maxAllowedW);
            this.collapsedHeight = S(66);

            int sbw = Math.Max(S(17), SystemInformation.VerticalScrollBarWidth);
            this.contentWidth = Math.Max(S(320), this.formWidth - S(34) - sbw);

            this.SuspendLayout();

            this.Width = formWidth;

            // Top bar: input on left, PROOFING pill + clock icon on right
            lblModeTag.Font = F("Segoe UI", 8f, FontStyle.Bold);
            lblModeTag.Padding = SP(7, 4, 7, 4);

            btnHistory.Location = new Point(formWidth - S(46), S(17));
            btnHistory.Size = new Size(S(32), S(32));

            int tagW = lblModeTag.PreferredWidth;
            int tagH = lblModeTag.PreferredHeight;
            lblModeTag.Location = new Point(btnHistory.Left - tagW - S(8), (collapsedHeight - tagH) / 2);

            txtInput.Location = new Point(S(20), S(14));
            txtInput.Size = new Size(Math.Max(S(180), lblModeTag.Left - S(30)), S(38));
            txtInput.Font = F("Segoe UI", 13.5f, FontStyle.Regular);

            prgLoading.Location = new Point(S(14), S(61));
            prgLoading.Size = new Size(formWidth - S(28), Math.Max(2, S(2)));

            // Results container
            pnlResultsWrapper.Location = new Point(S(12), S(65));
            pnlResultsWrapper.Width = formWidth - S(24);
            flpContent.Padding = SP(4, 2, 4, 12);

            // Title row
            pnlTitleRow.Width = contentWidth;
            pnlTitleRow.Height = S(56);
            pnlTitleRow.Margin = SP(0, 0, 0, 8);

            lblModeBadge.Font = F("Segoe UI", 8.5f, FontStyle.Bold);
            lblModeBadge.Padding = SP(8, 4, 8, 4);

            lblCorrectedText.Location = new Point(S(2), S(4));
            lblCorrectedText.MaximumSize = new Size(Math.Max(S(180), contentWidth - S(115)), 0);
            lblCorrectedText.Font = F("Segoe UI Semibold", 14.5f, FontStyle.Bold);
            lblCorrectedText.Padding = SP(0, 0, 0, 6);

            // Badges
            flpBadgesCard.Margin = SP(0, 2, 0, 8);
            flpBadgesCard.MaximumSize = new Size(contentWidth, 0);
            foreach (var badge in new[] { lblStatusBadge, lblCefrBadge })
            {
                badge.Font = F("Segoe UI", 8.5f, FontStyle.Bold);
                badge.Padding = SP(8, 4, 8, 4);
                badge.Margin = SP(0, 0, 8, 4);
            }

            // Bubble cards & headers
            foreach (var b in allBubbles)
            {
                b.Width = contentWidth;
                b.MinimumSize = new Size(contentWidth, 0);
                b.MaximumSize = new Size(contentWidth, 0);
                b.Padding = SP(12, 8, 12, 10);
                b.Margin = SP(0, 0, 0, 8);
            }
            foreach (var h in allBubbleHeaders)
            {
                h.Font = F("Segoe UI", 8.5f, FontStyle.Bold);
                h.Margin = SP(0, 0, 0, 4);
            }

            int bodyMaxW = Math.Max(S(200), contentWidth - S(28));
            lblTranslationText.MaximumSize = new Size(bodyMaxW, 0);
            lblTranslationText.Font = F("Segoe UI", 9.5f, FontStyle.Italic);

            lblCorrectionsText.MaximumSize = new Size(bodyMaxW, 0);
            lblCorrectionsText.Font = F("Segoe UI", 9.5f, FontStyle.Regular);

            lblAdviceText.MaximumSize = new Size(bodyMaxW, 0);
            lblAdviceText.Font = F("Segoe UI", 9.5f, FontStyle.Regular);

            lblNaturalText.MaximumSize = new Size(bodyMaxW, 0);
            lblNaturalText.Font = F("Segoe UI", 9.5f, FontStyle.Italic);

            // Actions row
            flpActions.Margin = SP(0, 4, 0, 4);
            btnCopy.Font = F("Segoe UI", 9f, FontStyle.Regular);
            btnCopy.Padding = SP(12, 4, 12, 4);
            btnCopy.MinimumSize = new Size(0, S(34));
            btnCopy.Height = S(34);

            lblToast.Font = F("Segoe UI", 9f, FontStyle.Regular);
            lblToast.Margin = SP(12, 7, 0, 0);

            // History view
            pnlHistoryWrapper.Location = new Point(S(12), S(65));
            pnlHistoryWrapper.Width = formWidth - S(24);
            pnlHistHeader.Height = S(28);
            lblHistTitle.Font = F("Segoe UI", 8.5f, FontStyle.Bold);
            lblHistTitle.Location = new Point(S(4), S(4));
            lblHistHint.Font = F("Segoe UI", 8f, FontStyle.Italic);
            lblHistHint.Location = new Point(Math.Max(S(180), pnlHistoryWrapper.Width - lblHistHint.PreferredWidth - S(8)), S(4));
            flpHistoryList.Padding = SP(2, 2, 2, 2);

            if (!pnlResultsWrapper.Visible && !pnlHistoryWrapper.Visible)
            {
                this.Height = collapsedHeight;
            }

            this.Location = new Point(
                workArea.Left + (workArea.Width - this.Width) / 2,
                workArea.Top + (int)(workArea.Height * 0.14)
            );

            this.ResumeLayout(true);

            if (pnlResultsWrapper.Visible && currentResult != null)
            {
                RenderResult(currentResult);
            }
            else if (pnlHistoryWrapper.Visible)
            {
                OpenHistoryView();
            }
            else
            {
                ApplyRoundedCorners();
                this.Invalidate();
            }
        }

        private FlowLayoutPanel CreateBubbleCard(Color bg, Color border)
        {
            var pnl = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = bg,
                Visible = false
            };
            pnl.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                int rad = Math.Max(4, S(6));
                using (var path = GetRoundedRectPath(new Rectangle(0, 0, pnl.Width - 1, pnl.Height - 1), rad))
                using (var pen = new Pen(border, 1.2f * dpiScale))
                {
                    e.Graphics.DrawPath(pen, path);
                }
            };
            allBubbles.Add(pnl);
            return pnl;
        }

        private Label CreateBubbleHeader(string text, Color fore)
        {
            var lbl = new Label
            {
                Text = text,
                ForeColor = fore,
                AutoSize = true
            };
            allBubbleHeaders.Add(lbl);
            return lbl;
        }

        private Label CreatePillBadge()
        {
            return new Label
            {
                AutoSize = true,
                ForeColor = Color.White,
                BackColor = Color.FromArgb(50, 52, 60),
                Visible = false
            };
        }

        private void ApplyRoundedCorners()
        {
            try
            {
                int preference = DWMWCP_ROUND;
                DwmSetWindowAttribute(this.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
            }
            catch { }

            try
            {
                int r = Math.Max(12, S(16));
                IntPtr hRgn = CreateRoundRectRgn(0, 0, this.Width + 1, this.Height + 1, r, r);
                this.Region = Region.FromHrgn(hRgn);
                DeleteObject(hRgn);
            }
            catch { }
        }

        private void ProofingForm_Paint(object sender, PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int rad = Math.Max(6, S(8));
            using (var path = GetRoundedRectPath(new Rectangle(0, 0, this.Width - 1, this.Height - 1), rad))
            using (var pen = new Pen(Color.FromArgb(42, 74, 96), 1.2f * dpiScale))
            {
                e.Graphics.DrawPath(pen, path);
            }
        }

        private GraphicsPath GetRoundedRectPath(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int diameter = radius * 2;
            path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
            path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
            path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (pnlHistoryWrapper != null && pnlHistoryWrapper.Visible)
                    CloseHistoryView();
                else
                    HidePalette();
                return true;
            }

            if (keyData == Keys.Tab)
            {
                ToggleHistoryView();
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        public void Summon()
        {
            hasBeenFocused = false;
            isSummoning = true;

            try
            {
                Point cur = Cursor.Position;
                Screen activeScreen = Screen.FromPoint(cur);
                float currentScale = DpiHelper.GetScaleForPoint(cur);
                if (Math.Abs(currentScale - this.dpiScale) > 0.02f)
                {
                    ApplyDpiLayout(currentScale, activeScreen);
                }
                else
                {
                    Rectangle wa = activeScreen.WorkingArea;
                    this.Location = new Point(
                        wa.Left + (wa.Width - this.Width) / 2,
                        wa.Top + (int)(wa.Height * 0.14)
                    );
                }
            }
            catch { }

            try
            {
                IntPtr foreWnd = GetForegroundWindow();
                uint foreThread = GetWindowThreadProcessId(foreWnd, IntPtr.Zero);
                uint appThread = GetCurrentThreadId();

                if (foreThread != 0 && foreThread != appThread)
                {
                    AttachThreadInput(appThread, foreThread, true);
                    ShowWindow(this.Handle, SW_RESTORE);
                    BringWindowToTop(this.Handle);
                    SetForegroundWindow(this.Handle);
                    this.Activate();
                    AttachThreadInput(appThread, foreThread, false);
                }
                else
                {
                    ShowWindow(this.Handle, SW_RESTORE);
                    BringWindowToTop(this.Handle);
                    SetForegroundWindow(this.Handle);
                    this.Activate();
                }
            }
            catch { }

            this.Show();
            this.WindowState = FormWindowState.Normal;
            this.BringToFront();
            ApplyRoundedCorners();

            txtInput.Focus();
            txtInput.SelectAll();

            var timer = new System.Windows.Forms.Timer { Interval = 350 };
            timer.Tick += (s, e) =>
            {
                isSummoning = false;
                timer.Stop();
                timer.Dispose();
            };
            timer.Start();
        }

        public void HidePalette()
        {
            if (isSummoning || isOpeningModal) return;
            if (pnlHistoryWrapper.Visible)
            {
                CloseHistoryView();
            }
            this.Hide();
            GeminiTranslator.TrimMemory();
        }

        public void ForceHide()
        {
            if (pnlHistoryWrapper.Visible) CloseHistoryView();
            this.Hide();
        }

        public void CollapseResults()
        {
            pnlResultsWrapper.Visible = false;
            pnlHistoryWrapper.Visible = false;
            this.Height = collapsedHeight;
            currentResult = null;
            lblToast.Text = "";
            btnCopy.Text = "Copy Corrected Text (Enter)";
            ApplyRoundedCorners();
        }

        private void ExpandResults()
        {
            pnlHistoryWrapper.Visible = false;
            pnlResultsWrapper.Visible = true;
            flpContent.PerformLayout();

            pnlTitleRow.Width = contentWidth;
            pnlTitleRow.Height = Math.Max(S(50), lblCorrectedText.Height + S(12));
            lblModeBadge.Location = new Point(pnlTitleRow.Width - lblModeBadge.Width - S(4), S(6));

            int preferredContentHeight = flpContent.PreferredSize.Height;
            Screen scr = Screen.FromControl(this);
            int maxScreenHeight = (int)(scr.WorkingArea.Height * 0.78);

            int targetResultsHeight = Math.Min(preferredContentHeight + S(10), maxScreenHeight - collapsedHeight - S(24));
            pnlResultsWrapper.Height = Math.Max(S(70), targetResultsHeight);
            this.Height = collapsedHeight + pnlResultsWrapper.Height + S(8);
            ApplyRoundedCorners();
            this.Invalidate();
        }

        private void TxtInput_TextChanged(object sender, EventArgs e)
        {
            string current = txtInput.Text.Trim();
            if (string.IsNullOrEmpty(current))
            {
                CollapseResults();
            }
            else if (currentResult != null && !string.Equals(current, lastProofedQuery, StringComparison.OrdinalIgnoreCase))
            {
                btnCopy.Text = "Proofread (Enter)";
            }
            else if (currentResult != null)
            {
                btnCopy.Text = "Copy Corrected Text (Enter)";
            }
        }

        private void TxtInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                if (pnlHistoryWrapper.Visible) CloseHistoryView();
                else HidePalette();
                return;
            }

            if (e.KeyCode == Keys.Down)
            {
                if (!pnlHistoryWrapper.Visible)
                {
                    e.Handled = true;
                    ToggleHistoryView();
                    return;
                }
                else if (flpHistoryList.Controls.Count > 0)
                {
                    e.Handled = true;
                    NavigateHistory(1);
                    return;
                }
            }

            if (e.KeyCode == Keys.Up && pnlHistoryWrapper.Visible && flpHistoryList.Controls.Count > 0)
            {
                e.Handled = true;
                NavigateHistory(-1);
                return;
            }

            if (e.Control && e.KeyCode == Keys.Back)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                HandleCtrlBackspace();
                return;
            }

            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;

                if (pnlHistoryWrapper.Visible && historySelectedIndex >= 0 && historySelectedIndex < flpHistoryList.Controls.Count)
                {
                    var selectedRow = flpHistoryList.Controls[historySelectedIndex] as ProofingHistoryRowControl;
                    if (selectedRow != null)
                    {
                        LoadFromHistory(selectedRow.Result);
                        return;
                    }
                }

                string currentQuery = txtInput.Text.Trim();
                if (pnlResultsWrapper.Visible && currentResult != null &&
                    string.Equals(currentQuery, lastProofedQuery, StringComparison.OrdinalIgnoreCase))
                {
                    CopyCurrentCorrection();
                }
                else
                {
                    PerformProofreading();
                }
                return;
            }

            if (e.Control && e.KeyCode == Keys.S)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                OpenSettings();
                return;
            }
        }

        private void HandleCtrlBackspace()
        {
            int selStart = txtInput.SelectionStart;
            int selLen = txtInput.SelectionLength;

            if (selLen > 0)
            {
                txtInput.SelectedText = "";
                return;
            }

            if (selStart <= 0) return;

            string text = txtInput.Text;
            int i = selStart - 1;

            while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
            while (i >= 0 && !char.IsWhiteSpace(text[i])) i--;

            int deleteFrom = i + 1;
            int count = selStart - deleteFrom;

            if (count > 0)
            {
                txtInput.Text = text.Remove(deleteFrom, count);
                txtInput.SelectionStart = deleteFrom;
                txtInput.SelectionLength = 0;
            }
        }

        public void ToggleHistoryView()
        {
            if (pnlHistoryWrapper.Visible) CloseHistoryView();
            else OpenHistoryView();
        }

        private void OpenHistoryView()
        {
            pnlResultsWrapper.Visible = false;
            flpHistoryList.Controls.Clear();
            historySelectedIndex = -1;

            var recent = ProofingHistoryManager.GetRecentProofings(20);

            if (recent.Count == 0)
            {
                var lblEmpty = new Label
                {
                    Text = "No proofing history yet. Type a German sentence and press Enter!",
                    Font = F("Segoe UI", 9.5f, FontStyle.Italic),
                    ForeColor = Color.FromArgb(148, 163, 184),
                    Padding = SP(12, 12, 12, 12),
                    AutoSize = true
                };
                flpHistoryList.Controls.Add(lblEmpty);
            }
            else
            {
                for (int i = 0; i < recent.Count; i++)
                {
                    var r = recent[i];
                    var row = new ProofingHistoryRowControl(r, i, contentWidth, dpiScale);
                    row.RowClicked += (selectedResult) =>
                    {
                        LoadFromHistory(selectedResult);
                    };
                    flpHistoryList.Controls.Add(row);
                }
            }

            pnlHistoryWrapper.Visible = true;
            lblHistHint.Location = new Point(Math.Max(S(180), pnlHistoryWrapper.Width - lblHistHint.PreferredWidth - S(8)), S(4));
            int targetHeight = Math.Min(S(400), Math.Max(S(120), (recent.Count * S(48)) + S(40)));
            pnlHistoryWrapper.Height = targetHeight;
            this.Height = collapsedHeight + targetHeight + S(8);
            ApplyRoundedCorners();
            this.Invalidate();
        }

        private void CloseHistoryView()
        {
            pnlHistoryWrapper.Visible = false;
            if (currentResult != null) ExpandResults();
            else
            {
                this.Height = collapsedHeight;
                ApplyRoundedCorners();
            }
        }

        private void NavigateHistory(int delta)
        {
            if (flpHistoryList.Controls.Count == 0) return;

            int prev = historySelectedIndex;
            historySelectedIndex += delta;
            if (historySelectedIndex < 0) historySelectedIndex = flpHistoryList.Controls.Count - 1;
            if (historySelectedIndex >= flpHistoryList.Controls.Count) historySelectedIndex = 0;

            if (prev >= 0 && prev < flpHistoryList.Controls.Count)
            {
                var rowPrev = flpHistoryList.Controls[prev] as ProofingHistoryRowControl;
                if (rowPrev != null) rowPrev.SetSelected(false);
            }

            var rowNew = flpHistoryList.Controls[historySelectedIndex] as ProofingHistoryRowControl;
            if (rowNew != null)
            {
                rowNew.SetSelected(true);
                flpHistoryList.ScrollControlIntoView(rowNew);
            }
        }

        private void LoadFromHistory(ProofingResult res)
        {
            if (res == null) return;
            pnlHistoryWrapper.Visible = false;
            txtInput.Text = res.Input;
            lastProofedQuery = res.Input;
            RenderResult(res);
            txtInput.Focus();
            txtInput.SelectAll();
        }

        private void RenderPartialCorrected(string partialText)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;
            try
            {
                string clean = (partialText ?? "").Trim();
                SetCorrectedFontSize(clean);
                lblCorrectedText.Text = clean;

                flpBadgesCard.Visible = false;
                pnlTranslationBubble.Visible = false;
                pnlCorrectionsBubble.Visible = false;
                pnlAdviceBubble.Visible = false;
                pnlNaturalBubble.Visible = false;

                pnlHistoryWrapper.Visible = false;
                pnlResultsWrapper.Visible = true;
                pnlTitleRow.Width = contentWidth;
                pnlTitleRow.Height = Math.Max(S(50), lblCorrectedText.Height + S(12));
                lblModeBadge.Location = new Point(pnlTitleRow.Width - lblModeBadge.Width - S(4), S(6));

                pnlResultsWrapper.Height = Math.Max(S(70), pnlTitleRow.Height + S(12));
                this.Height = collapsedHeight + pnlResultsWrapper.Height + S(8);
                ApplyRoundedCorners();
                this.Invalidate();
            }
            catch { }
        }

        private void SetCorrectedFontSize(string text)
        {
            if (text.Length > 80)
                lblCorrectedText.Font = F("Segoe UI Semibold", 11.5f, FontStyle.Bold);
            else if (text.Length > 45)
                lblCorrectedText.Font = F("Segoe UI Semibold", 13f, FontStyle.Bold);
            else
                lblCorrectedText.Font = F("Segoe UI", 15f, FontStyle.Bold);
        }

        private void PerformProofreading()
        {
            string query = txtInput.Text.Trim();
            if (string.IsNullOrEmpty(query)) return;

            lastProofedQuery = query;
            lblToast.Text = "";

            // 1. Instant 0ms cache hit
            var cached = GeminiProofreader.CheckCache(query);
            if (cached != null)
            {
                RenderResult(cached);
                prgLoading.Visible = false;
                btnCopy.Text = "Copy Corrected Text (Enter)";
                ProofingHistoryManager.Append(cached);
                return;
            }

            prgLoading.Visible = true;
            lblToast.ForeColor = Color.FromArgb(56, 189, 248);
            lblToast.Text = "⚡ Proofreading...";
            string capturedQuery = query;

            Task.Factory.StartNew(() =>
            {
                string err;
                var res = GeminiProofreader.Proofread(capturedQuery, config, (partialCorrected) =>
                {
                    try
                    {
                        this.BeginInvoke(new Action(() =>
                        {
                            if (!string.Equals(lastProofedQuery, capturedQuery, StringComparison.Ordinal)) return;
                            RenderPartialCorrected(partialCorrected);
                        }));
                    }
                    catch { }
                }, CancellationToken.None, out err);

                try
                {
                    this.BeginInvoke(new Action(() =>
                    {
                        if (!string.Equals(lastProofedQuery, capturedQuery, StringComparison.Ordinal)) return;
                        prgLoading.Visible = false;
                        lblToast.Text = "";
                        lblToast.ForeColor = Color.FromArgb(74, 222, 128);

                        if (res != null)
                        {
                            RenderResult(res);
                            ProofingHistoryManager.Append(res);
                            btnCopy.Text = "Copy Corrected Text (Enter)";
                        }
                        else
                        {
                            MessageBox.Show(this, err ?? "Error proofreading text.", "German Proofing Palette", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }
                    }));
                }
                catch { }
            });
        }

        private void RenderResult(ProofingResult res)
        {
            currentResult = res;

            string corrected = (res.CorrectedText ?? res.Input ?? "").Trim();
            SetCorrectedFontSize(corrected);
            lblCorrectedText.Text = corrected;
            lblCorrectedText.ForeColor = res.IsCorrect ? Color.FromArgb(134, 239, 172) : Color.White;

            // Status Badge
            if (res.IsCorrect || (res.Corrections != null && res.Corrections.Count == 0 && string.Equals(corrected, (res.Input ?? "").Trim(), StringComparison.Ordinal)))
            {
                lblStatusBadge.BackColor = Color.FromArgb(21, 128, 61); // Emerald Green
                lblStatusBadge.ForeColor = Color.White;
                lblStatusBadge.Text = "✓ CORRECT & NATURAL";
            }
            else
            {
                int cnt = (res.Corrections != null) ? res.Corrections.Count : 0;
                lblStatusBadge.BackColor = Color.FromArgb(180, 83, 9); // Warm Amber
                lblStatusBadge.ForeColor = Color.White;
                lblStatusBadge.Text = cnt > 0 ? string.Format("✎ {0} CORRECTION{1}", cnt, cnt == 1 ? "" : "S") : "✎ POLISHED";
            }
            lblStatusBadge.Visible = true;

            // CEFR Badge
            if (!string.IsNullOrEmpty(res.CefrLevel))
            {
                lblCefrBadge.BackColor = Color.FromArgb(126, 34, 206); // Purple
                lblCefrBadge.ForeColor = Color.White;
                lblCefrBadge.Text = "LEVEL: " + res.CefrLevel.ToUpperInvariant();
                lblCefrBadge.Visible = true;
            }
            else lblCefrBadge.Visible = false;

            flpBadgesCard.Visible = lblStatusBadge.Visible || lblCefrBadge.Visible;

            // English Translation Bubble (sanity check of what you wrote/meant)
            if (!string.IsNullOrWhiteSpace(res.EnglishTranslation))
            {
                lblTranslationText.Text = res.EnglishTranslation.Trim();
                pnlTranslationBubble.Visible = true;
            }
            else
            {
                pnlTranslationBubble.Visible = false;
            }

            // Corrections Bubble
            if (res.Corrections != null && res.Corrections.Count > 0)
            {
                var sb = new StringBuilder();
                for (int i = 0; i < res.Corrections.Count; i++)
                {
                    var c = res.Corrections[i];
                    if (i > 0) sb.AppendLine().AppendLine();
                    string headerLine = "• ";
                    if (!string.IsNullOrWhiteSpace(c.Original) && !string.IsNullOrWhiteSpace(c.Corrected))
                        headerLine += string.Format("\"{0}\"  →  \"{1}\"", c.Original, c.Corrected);
                    else if (!string.IsNullOrWhiteSpace(c.Corrected))
                        headerLine += string.Format("→  \"{0}\"", c.Corrected);

                    if (!string.IsNullOrWhiteSpace(c.Rule))
                        headerLine += string.Format("   [{0}]", c.Rule);

                    sb.Append(headerLine);
                    if (!string.IsNullOrWhiteSpace(c.Explanation))
                    {
                        sb.AppendLine();
                        sb.Append("  " + c.Explanation.Trim());
                    }
                }
                lblCorrectionsText.Text = sb.ToString();
                pnlCorrectionsBubble.Visible = true;
            }
            else
            {
                pnlCorrectionsBubble.Visible = false;
            }

            // Advice Bubble
            if (!string.IsNullOrWhiteSpace(res.Advice))
            {
                lblAdviceText.Text = res.Advice.Trim();
                pnlAdviceBubble.Visible = true;
            }
            else
            {
                pnlAdviceBubble.Visible = false;
            }

            // Natural Alternative Bubble
            if (!string.IsNullOrWhiteSpace(res.NaturalAlternative) &&
                !string.Equals(res.NaturalAlternative.Trim(), corrected, StringComparison.OrdinalIgnoreCase))
            {
                lblNaturalText.Text = res.NaturalAlternative.Trim();
                pnlNaturalBubble.Visible = true;
            }
            else
            {
                pnlNaturalBubble.Visible = false;
            }

            ExpandResults();
        }

        private void CopyCurrentCorrection()
        {
            if (currentResult != null && !string.IsNullOrEmpty(currentResult.CorrectedText))
            {
                Clipboard.SetText(currentResult.CorrectedText);
                lblToast.ForeColor = Color.FromArgb(74, 222, 128);
                lblToast.Text = "✓ Copied to Clipboard";
                btnCopy.Text = "✓ Copied!";

                var t = new System.Windows.Forms.Timer { Interval = 1600 };
                t.Tick += (s, e) =>
                {
                    btnCopy.Text = "Copy Corrected Text (Enter)";
                    lblToast.Text = "";
                    t.Stop();
                    t.Dispose();
                };
                t.Start();
            }
        }

        public void OpenSettings()
        {
            isOpeningModal = true;
            try
            {
                using (var dlg = new SettingsForm(config, dpiScale))
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        this.config = dlg.UpdatedConfig;
                        if (ConfigUpdated != null) ConfigUpdated(this.config);
                    }
                }
            }
            finally
            {
                isOpeningModal = false;
            }
        }
    }

    // ==========================================
    // PROOFING HISTORY ITEM ROW CONTROL
    // ==========================================
    public class ProofingHistoryRowControl : Panel
    {
        public ProofingResult Result { get; private set; }
        public int Index { get; private set; }
        public event Action<ProofingResult> RowClicked;

        private bool isHovered = false;
        private bool isSelected = false;
        private float dpiScale = 1.0f;

        public ProofingHistoryRowControl(ProofingResult res, int index, int rowWidth, float scale)
        {
            this.Result = res;
            this.Index = index;
            this.dpiScale = scale > 0.5f ? scale : 1.0f;

            this.Width = rowWidth;
            this.Height = DpiHelper.S(44, dpiScale);
            this.Margin = DpiHelper.SP(0, 0, 0, 4, dpiScale);
            this.BackColor = Color.FromArgb(30, 32, 40);
            this.Cursor = Cursors.Hand;
            this.DoubleBuffered = true;

            this.MouseEnter += (s, e) => { isHovered = true; Invalidate(); };
            this.MouseLeave += (s, e) => { isHovered = false; Invalidate(); };
            this.Click += (s, e) => { if (RowClicked != null) RowClicked(Result); };
        }

        public void SetSelected(bool sel)
        {
            isSelected = sel;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color bg = (isHovered || isSelected) ? Color.FromArgb(45, 50, 65) : Color.FromArgb(30, 32, 40);
            Color border = (isHovered || isSelected) ? Color.FromArgb(75, 110, 140) : Color.FromArgb(46, 50, 62);

            int rad = Math.Max(4, DpiHelper.S(6, dpiScale));
            using (var path = GetRowPath(new Rectangle(0, 0, Width - 1, Height - 1), rad))
            using (var brush = new SolidBrush(bg))
            using (var pen = new Pen(border, 1.2f * dpiScale))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }

            string origText = (Result.Input ?? "").Trim();
            string corrText = (Result.CorrectedText ?? origText).Trim();

            int pad = DpiHelper.S(14, dpiScale);
            int midGap = DpiHelper.S(24, dpiScale);
            int arrowW = DpiHelper.S(28, dpiScale);

            // Left: Original text
            using (var font = DpiHelper.CreateFont("Segoe UI Semibold", 9.5f, FontStyle.Regular, dpiScale))
            using (var brush = new SolidBrush(Color.FromArgb(203, 213, 225)))
            {
                var sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter };
                g.DrawString(origText, font, brush, new RectangleF(pad, 0, (Width / 2f) - midGap, Height), sf);
            }

            // Center arrow
            using (var font = DpiHelper.CreateFont("Segoe UI", 9f, FontStyle.Regular, dpiScale))
            using (var brush = new SolidBrush(Color.FromArgb(100, 116, 139)))
            {
                var sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Center };
                g.DrawString("→", font, brush, new RectangleF((Width / 2f) - (arrowW / 2f), 0, arrowW, Height), sf);
            }

            // Right: Corrected text (Emerald if already correct, Sky Cyan if corrected)
            Color rightColor = Result.IsCorrect ? Color.FromArgb(74, 222, 128) : Color.FromArgb(56, 189, 248);
            using (var font = DpiHelper.CreateFont("Segoe UI", 9.5f, FontStyle.Bold, dpiScale))
            using (var brush = new SolidBrush(rightColor))
            {
                var sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisCharacter };
                g.DrawString(corrText, font, brush, new RectangleF((Width / 2f) + pad, 0, (Width / 2f) - (pad * 2), Height), sf);
            }
        }

        private GraphicsPath GetRowPath(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int diameter = radius * 2;
            path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
            path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
            path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    // ==========================================
    // SETTINGS FORM (DPI-SCALED)
    // ==========================================
    public class SettingsForm : Form
    {
        public PaletteConfig UpdatedConfig { get; private set; }

        private TextBox txtApiKey;
        private ComboBox cmbModel;
        private CheckBox chkStartup;
        private Button btnProbe;
        private Button btnOpenHistory;
        private Label lblProbeStatus;

        public SettingsForm(PaletteConfig cfg, float scale = 1.0f)
        {
            if (scale < 0.75f) scale = DpiHelper.GetScaleForPoint(Cursor.Position);
            this.AutoScaleMode = AutoScaleMode.None;

            Func<int, int> S = (px) => DpiHelper.S(px, scale);

            this.UpdatedConfig = new PaletteConfig
            {
                ApiKey = cfg.ApiKey,
                Model = cfg.Model,
                StartWithWindows = cfg.StartWithWindows
            };

            this.Text = "German Palette Settings";
            this.ClientSize = new Size(S(500), S(320));
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.BackColor = Color.FromArgb(28, 28, 30);
            this.ForeColor = Color.FromArgb(240, 240, 240);
            this.Font = DpiHelper.CreateFont("Segoe UI", 9.5f, FontStyle.Regular, scale);

            int y = S(20);

            var lblKey = new Label { Text = "Gemini API Key:", Location = new Point(S(20), y), AutoSize = true };
            y += S(24);
            txtApiKey = new TextBox { Text = UpdatedConfig.ApiKey, Location = new Point(S(20), y), Width = S(460), BackColor = Color.FromArgb(36, 36, 40), ForeColor = Color.White };
            y += S(38);

            var lblMod = new Label { Text = "Gemini Model (type any new model or click Auto-Benchmark):", Location = new Point(S(20), y), AutoSize = true };
            y += S(24);
            cmbModel = new ComboBox { Location = new Point(S(20), y), Width = S(300), DropDownStyle = ComboBoxStyle.DropDown, BackColor = Color.FromArgb(36, 36, 40), ForeColor = Color.White };
            foreach (var mName in GeminiModelRegistry.GetKnownAndDiscoveredModels())
            {
                if (!cmbModel.Items.Contains(mName)) cmbModel.Items.Add(mName);
            }
            if (!string.IsNullOrWhiteSpace(UpdatedConfig.Model) && !cmbModel.Items.Contains(UpdatedConfig.Model))
            {
                cmbModel.Items.Insert(0, UpdatedConfig.Model);
            }
            cmbModel.Text = string.IsNullOrWhiteSpace(UpdatedConfig.Model) ? "gemini-3.5-flash-lite" : UpdatedConfig.Model;

            btnProbe = new Button { Text = "Auto-Benchmark", Location = new Point(S(330), y - S(1)), Width = S(150), Height = S(30), BackColor = Color.FromArgb(46, 46, 52), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            btnProbe.FlatAppearance.BorderColor = Color.FromArgb(64, 64, 70);
            btnProbe.Click += BtnProbe_Click;
            y += S(36);

            lblProbeStatus = new Label { Text = "", Location = new Point(S(20), y), Size = new Size(S(460), S(22)), ForeColor = Color.FromArgb(130, 205, 155) };
            y += S(26);

            chkStartup = new CheckBox { Text = "Launch German Palette in tray when Windows starts (Alt+M)", Checked = UpdatedConfig.StartWithWindows, Location = new Point(S(20), y), AutoSize = true };
            y += S(34);

            btnOpenHistory = new Button { Text = "Open Local History (history.jsonl)", Location = new Point(S(20), y), Width = S(280), Height = S(32), BackColor = Color.FromArgb(46, 46, 52), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            btnOpenHistory.FlatAppearance.BorderColor = Color.FromArgb(64, 64, 70);
            btnOpenHistory.Click += (s, e) =>
            {
                string p = LocalHistoryManager.GetHistoryFilePath();
                if (!File.Exists(p)) File.WriteAllText(p, "");
                Process.Start("notepad.exe", p);
            };
            y += S(46);

            var btnSave = new Button { Text = "Save", DialogResult = DialogResult.OK, Location = new Point(S(280), y), Width = S(95), Height = S(34), BackColor = Color.FromArgb(50, 50, 56), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            btnSave.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 76);
            btnSave.Click += (s, e) =>
            {
                UpdatedConfig.ApiKey = txtApiKey.Text.Trim();
                string chosenModel = (cmbModel.Text ?? "").Trim();
                UpdatedConfig.Model = string.IsNullOrEmpty(chosenModel) ? "gemini-3.5-flash-lite" : chosenModel;
                UpdatedConfig.StartWithWindows = chkStartup.Checked;
                UpdatedConfig.Save();
                UpdateWindowsStartup(UpdatedConfig.StartWithWindows);
            };

            var btnCancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(S(385), y), Width = S(95), Height = S(34), BackColor = Color.FromArgb(40, 40, 44), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            btnCancel.FlatAppearance.BorderColor = Color.FromArgb(60, 60, 66);

            this.Controls.Add(lblKey);
            this.Controls.Add(txtApiKey);
            this.Controls.Add(lblMod);
            this.Controls.Add(cmbModel);
            this.Controls.Add(btnProbe);
            this.Controls.Add(lblProbeStatus);
            this.Controls.Add(chkStartup);
            this.Controls.Add(btnOpenHistory);
            this.Controls.Add(btnSave);
            this.Controls.Add(btnCancel);
        }

        private void BtnProbe_Click(object sender, EventArgs e)
        {
            btnProbe.Enabled = false;
            lblProbeStatus.Text = "Discovering & benchmarking live Gemini models...";
            string key = txtApiKey.Text.Trim();
            Task.Factory.StartNew(() =>
            {
                List<string> discovered;
                string statusMsg;
                string best = GeminiModelRegistry.BenchmarkFastestModel(key, out discovered, out statusMsg);
                this.Invoke(new Action(() =>
                {
                    btnProbe.Enabled = true;
                    cmbModel.Items.Clear();
                    foreach (var mName in discovered) cmbModel.Items.Add(mName);
                    if (!cmbModel.Items.Contains(best)) cmbModel.Items.Insert(0, best);
                    cmbModel.Text = best;
                    lblProbeStatus.Text = statusMsg;
                }));
            });
        }

        public static void UpdateWindowsStartup(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key != null)
                    {
                        if (enable) key.SetValue("GermanPalette", "\"" + Application.ExecutablePath + "\" --silent");
                        else key.DeleteValue("GermanPalette", false);
                    }
                }
            }
            catch { }
        }
    }

    // ==========================================
    // DEDICATED NATIVE WINDOW HOTKEY LISTENER
    // ==========================================
    public class HotkeyListenerWindow : NativeWindow, IDisposable
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern int RegisterWindowMessage(string lpString);

        private const int WM_HOTKEY = 0x0312;
        private static readonly int WM_SUMMON_PALETTE = RegisterWindowMessage("GermanPalette_Summon_Message");
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_SHIFT = 0x0004;
        private const uint MOD_NOREPEAT = 0x4000;

        public const int HOTKEY_ALT_M = 9001;
        public const int HOTKEY_ALT_N = 9002;

        public event Action<int> HotkeyTriggered;
        public event Action SummonRequested;

        public bool AltMRegistered { get; private set; }
        public bool AltNRegistered { get; private set; }

        private System.Windows.Forms.Timer retryTimer;

        public HotkeyListenerWindow()
        {
            CreateHandle(new CreateParams());
            TryRegister();

            // Background keeper: retries registration every 2.5s if not yet registered
            retryTimer = new System.Windows.Forms.Timer { Interval = 2500 };
            retryTimer.Tick += (s, e) =>
            {
                if (!AltMRegistered || !AltNRegistered) TryRegister();
            };
            retryTimer.Start();
        }

        public bool TryRegister()
        {
            string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GermanPalette", "hotkey.log");
            if (!AltMRegistered)
            {
                AltMRegistered = RegisterHotKey(Handle, HOTKEY_ALT_M, MOD_ALT | MOD_NOREPEAT, (uint)Keys.M);
                int err = Marshal.GetLastWin32Error();
                if (!AltMRegistered)
                {
                    AltMRegistered = RegisterHotKey(Handle, HOTKEY_ALT_M, MOD_ALT, (uint)Keys.M);
                    err = Marshal.GetLastWin32Error();
                }
                try { File.AppendAllText(logPath, string.Format("[{0}] Handle={1}, Register Alt+M: {2}, Win32Err: {3}\r\n", DateTime.Now, Handle, AltMRegistered, err)); } catch {}
            }

            if (!AltNRegistered)
            {
                AltNRegistered = RegisterHotKey(Handle, HOTKEY_ALT_N, MOD_ALT | MOD_NOREPEAT, (uint)Keys.N);
                int err2 = Marshal.GetLastWin32Error();
                if (!AltNRegistered)
                {
                    AltNRegistered = RegisterHotKey(Handle, HOTKEY_ALT_N, MOD_ALT, (uint)Keys.N);
                    err2 = Marshal.GetLastWin32Error();
                }
                try { File.AppendAllText(logPath, string.Format("[{0}] Handle={1}, Register Alt+N: {2}, Win32Err: {3}\r\n", DateTime.Now, Handle, AltNRegistered, err2)); } catch {}
            }

            return AltMRegistered;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GermanPalette", "hotkey.log");
                try { File.AppendAllText(logPath, string.Format("[{0}] WM_HOTKEY received! id={1}\r\n", DateTime.Now, id)); } catch {}
                if (HotkeyTriggered != null)
                {
                    HotkeyTriggered(id);
                }
            }
            else if (m.Msg == WM_SUMMON_PALETTE)
            {
                string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GermanPalette", "hotkey.log");
                try { File.AppendAllText(logPath, string.Format("[{0}] WM_SUMMON_PALETTE received via IPC broadcast!\r\n", DateTime.Now)); } catch {}
                if (SummonRequested != null)
                {
                    SummonRequested();
                }
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (retryTimer != null)
            {
                retryTimer.Stop();
                retryTimer.Dispose();
                retryTimer = null;
            }
            if (AltMRegistered) UnregisterHotKey(Handle, HOTKEY_ALT_M);
            if (AltNRegistered) UnregisterHotKey(Handle, HOTKEY_ALT_N);
            DestroyHandle();
        }
    }

    // ==========================================
    // SYSTEM TRAY CONTEXT (SILENT STARTUP)
    // ==========================================
    public class PaletteAppContext : ApplicationContext
    {
        private HotkeyListenerWindow hotkeyWindow;
        private NotifyIcon trayIcon;
        private PaletteConfig config;
        private PaletteForm paletteForm;
        private ProofingForm proofingForm;
        private DateTime lastHotKeyTime = DateTime.MinValue;
        private EventWaitHandle summonEvent;
        private Thread summonThread;
        private volatile bool isExiting = false;

        public PaletteAppContext(bool summonOnStartup = true)
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                ServicePointManager.DefaultConnectionLimit = 32;
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.UseNagleAlgorithm = false;
            }
            catch { }

            config = PaletteConfig.Load();
            paletteForm = new PaletteForm(config);
            proofingForm = new ProofingForm(config);

            paletteForm.ConfigUpdated += (newCfg) =>
            {
                this.config = newCfg;
                if (proofingForm != null && !proofingForm.IsDisposed) proofingForm.SetConfig(newCfg);
            };
            proofingForm.ConfigUpdated += (newCfg) =>
            {
                this.config = newCfg;
                if (paletteForm != null && !paletteForm.IsDisposed) paletteForm.SetConfig(newCfg);
            };

            IntPtr forceHandle = paletteForm.Handle; // Ensure window handles are created so BeginInvoke is always ready
            IntPtr forceHandle2 = proofingForm.Handle;

            // Pre-warm local caches and TLS connection
            GeminiTranslator.WarmCache();
            GeminiProofreader.WarmCache();
            GeminiTranslator.PrewarmConnection(config.ApiKey, config.Model);

            // Listen for second-instance summon events via Named EventWaitHandle
            try
            {
                summonEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "GermanPalette_Summon_Event");
                summonThread = new Thread(() =>
                {
                    while (!isExiting)
                    {
                        try
                        {
                            if (summonEvent.WaitOne())
                            {
                                if (isExiting) break;
                                string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GermanPalette", "hotkey.log");
                                try { File.AppendAllText(logPath, string.Format("[{0}] IPC SummonEvent triggered from second instance!\r\n", DateTime.Now)); } catch { }

                                if (paletteForm != null && !paletteForm.IsDisposed)
                                {
                                    paletteForm.BeginInvoke(new Action(() =>
                                    {
                                        SummonPalette();
                                    }));
                                }
                            }
                        }
                        catch { }
                    }
                }) { IsBackground = true };
                summonThread.Start();
            }
            catch { }

            // Register Hotkeys
            hotkeyWindow = new HotkeyListenerWindow();
            hotkeyWindow.HotkeyTriggered += (id) =>
            {
                OnHotKeyPressed(id);
            };

            // Setup System Tray
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open Translator (Alt+M)", null, (s, e) => SummonPalette());
            menu.Items.Add("Open Proofing (Alt+N)", null, (s, e) => SummonProofing());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Translation History (history.jsonl)", null, (s, e) => OpenHistoryFile());
            menu.Items.Add("Proofing History (proofing_history.jsonl)", null, (s, e) => OpenProofingHistoryFile());
            menu.Items.Add("Settings (Ctrl+S)", null, (s, e) => paletteForm.OpenSettings());
            menu.Items.Add(new ToolStripSeparator());
            var mnuStartup = new ToolStripMenuItem("Launch with Windows") { Checked = config.StartWithWindows };
            mnuStartup.Click += (s, e) =>
            {
                config.StartWithWindows = !config.StartWithWindows;
                mnuStartup.Checked = config.StartWithWindows;
                config.Save();
                SettingsForm.UpdateWindowsStartup(config.StartWithWindows);
            };
            menu.Items.Add(mnuStartup);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (s, e) => ExitApp());

            Icon appIco = null;
            string icoPath = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "app.ico");
            if (File.Exists(icoPath))
            {
                try { appIco = new Icon(icoPath); } catch { }
            }
            if (appIco == null) appIco = SystemIcons.Application;

            trayIcon = new NotifyIcon
            {
                Icon = appIco,
                ContextMenuStrip = menu,
                Text = "German Palette (Alt+M / Alt+N)",
                Visible = true
            };
            trayIcon.DoubleClick += (s, e) => SummonPalette();
            trayIcon.Click += (s, e) =>
            {
                MouseEventArgs me = e as MouseEventArgs;
                if (me != null && me.Button == MouseButtons.Left)
                {
                    SummonPalette();
                }
            };

            if (config.StartWithWindows)
            {
                SettingsForm.UpdateWindowsStartup(true);
            }

            if (summonOnStartup)
            {
                var startTimer = new System.Windows.Forms.Timer { Interval = 150 };
                startTimer.Tick += (s, e) =>
                {
                    startTimer.Stop();
                    startTimer.Dispose();
                    SummonPalette();
                };
                startTimer.Start();
            }
        }

        private void SummonPalette()
        {
            string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GermanPalette", "hotkey.log");
            try { File.AppendAllText(logPath, string.Format("[{0}] SummonPalette() called! paletteForm.Visible was {1}\r\n", DateTime.Now, paletteForm != null && paletteForm.Visible)); } catch {}
            GeminiTranslator.PrewarmConnection(config.ApiKey, config.Model);
            if (proofingForm != null && !proofingForm.IsDisposed && proofingForm.Visible)
            {
                proofingForm.ForceHide();
            }
            if (paletteForm != null && !paletteForm.IsDisposed)
            {
                paletteForm.Summon();
            }
        }

        private void SummonProofing()
        {
            string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GermanPalette", "hotkey.log");
            try { File.AppendAllText(logPath, string.Format("[{0}] SummonProofing() called! proofingForm.Visible was {1}\r\n", DateTime.Now, proofingForm != null && proofingForm.Visible)); } catch {}
            GeminiTranslator.PrewarmConnection(config.ApiKey, config.Model);
            if (paletteForm != null && !paletteForm.IsDisposed && paletteForm.Visible)
            {
                paletteForm.ForceHide();
            }
            if (proofingForm != null && !proofingForm.IsDisposed)
            {
                proofingForm.Summon();
            }
        }

        public void OnHotKeyPressed(int hotkeyId)
        {
            string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GermanPalette", "hotkey.log");
            // Debounce hotkey by 250ms to eliminate any double-fire bounce
            if ((DateTime.UtcNow - lastHotKeyTime).TotalMilliseconds < 250)
            {
                try { File.AppendAllText(logPath, string.Format("[{0}] OnHotKeyPressed(id={1}) debounced (ignored)\r\n", DateTime.Now, hotkeyId)); } catch {}
                return;
            }
            lastHotKeyTime = DateTime.UtcNow;

            if (hotkeyId == HotkeyListenerWindow.HOTKEY_ALT_N)
            {
                try { File.AppendAllText(logPath, string.Format("[{0}] Alt+N Proofing firing! proofingForm.Visible={1}\r\n", DateTime.Now, proofingForm.Visible)); } catch {}
                if (proofingForm.Visible)
                {
                    proofingForm.HidePalette();
                }
                else
                {
                    SummonProofing();
                }
            }
            else
            {
                try { File.AppendAllText(logPath, string.Format("[{0}] Alt+M Translator firing! paletteForm.Visible={1}\r\n", DateTime.Now, paletteForm.Visible)); } catch {}
                if (paletteForm.Visible)
                {
                    paletteForm.HidePalette();
                }
                else
                {
                    SummonPalette();
                }
            }
        }

        private void OpenHistoryFile()
        {
            string p = LocalHistoryManager.GetHistoryFilePath();
            if (!File.Exists(p)) File.WriteAllText(p, "");
            Process.Start("notepad.exe", p);
        }

        private void OpenProofingHistoryFile()
        {
            string p = ProofingHistoryManager.GetHistoryFilePath();
            if (!File.Exists(p)) File.WriteAllText(p, "");
            Process.Start("notepad.exe", p);
        }

        private void ExitApp()
        {
            isExiting = true;
            if (summonEvent != null)
            {
                try { summonEvent.Set(); } catch { }
                try { summonEvent.Dispose(); } catch { }
                summonEvent = null;
            }
            if (hotkeyWindow != null) hotkeyWindow.Dispose();
            if (trayIcon != null)
            {
                trayIcon.Visible = false;
                trayIcon.Dispose();
            }
            if (paletteForm != null) paletteForm.Dispose();
            if (proofingForm != null) proofingForm.Dispose();
            Application.Exit();
        }
    }

    // ==========================================
    // MAIN ENTRY POINT (CRISP DPI-AWARE, SINGLE INSTANCE)
    // ==========================================
    internal static class Program
    {
        [DllImport("shcore.dll")]
        private static extern int SetProcessDpiAwareness(int awareness);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern int RegisterWindowMessage(string lpString);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        private const uint HWND_BROADCAST = 0xffff;

        private static System.Threading.Mutex appMutex;

        [STAThread]
        private static void Main(string[] args)
        {
            bool createdNew;
            appMutex = new System.Threading.Mutex(true, "GermanPalette_Global_Single_Instance_Mutex", out createdNew);
            if (!createdNew)
            {
                // Signal running instance to summon window
                try
                {
                    using (var evt = EventWaitHandle.OpenExisting("GermanPalette_Summon_Event"))
                    {
                        evt.Set();
                    }
                }
                catch { }
                return;
            }

            // Crisp, high-DPI rendering across Windows 10/11
            try
            {
                SetProcessDpiAwareness(2); // PROCESS_PER_MONITOR_DPI_AWARE
            }
            catch
            {
                try { SetProcessDPIAware(); } catch { }
            }

            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                bool silent = (args != null && args.Length > 0 && args[0].ToLowerInvariant().Contains("silent"));
                var ctx = new PaletteAppContext(!silent);
                Application.Run(ctx);
            }
            catch (Exception ex)
            {
                string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GermanPalette", "crash.log");
                File.WriteAllText(p, ex.ToString());
            }
            finally
            {
                if (appMutex != null)
                {
                    try { appMutex.ReleaseMutex(); } catch { }
                    appMutex.Dispose();
                }
            }
        }
    }
}
