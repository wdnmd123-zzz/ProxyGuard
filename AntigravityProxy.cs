using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ProxyGuard
{
    // =====================================================================================
    //  JSONC (JSON with comments + trailing commas) tree + lossless-preserving serializer.
    //  Only proxy.* fields are edited; every other member is round-tripped untouched.
    // =====================================================================================
    internal enum JsoncKind
    {
        Null,
        Bool,
        Number,
        String,
        Array,
        Object
    }

    internal sealed class JsoncNode
    {
        public JsoncKind Kind;
        public string StringValue;
        public string NumberText;
        public bool BoolValue;
        public List<JsoncNode> Items;
        public List<KeyValuePair<string, JsoncNode>> Members;

        public static JsoncNode NewObject()
        {
            JsoncNode n = new JsoncNode();
            n.Kind = JsoncKind.Object;
            n.Members = new List<KeyValuePair<string, JsoncNode>>();
            return n;
        }

        public static JsoncNode NewArray()
        {
            JsoncNode n = new JsoncNode();
            n.Kind = JsoncKind.Array;
            n.Items = new List<JsoncNode>();
            return n;
        }

        public static JsoncNode NewString(string value)
        {
            JsoncNode n = new JsoncNode();
            n.Kind = JsoncKind.String;
            n.StringValue = value != null ? value : string.Empty;
            return n;
        }

        public static JsoncNode NewNumber(int value)
        {
            JsoncNode n = new JsoncNode();
            n.Kind = JsoncKind.Number;
            n.NumberText = value.ToString(CultureInfo.InvariantCulture);
            return n;
        }

        public static JsoncNode NewBool(bool value)
        {
            JsoncNode n = new JsoncNode();
            n.Kind = JsoncKind.Bool;
            n.BoolValue = value;
            return n;
        }

        public JsoncNode Get(string name)
        {
            if (Kind != JsoncKind.Object || Members == null || name == null)
            {
                return null;
            }
            for (int i = 0; i < Members.Count; i++)
            {
                if (string.Equals(Members[i].Key, name, StringComparison.Ordinal))
                {
                    return Members[i].Value;
                }
            }
            return null;
        }

        public JsoncNode GetIgnoreCase(string name)
        {
            if (Kind != JsoncKind.Object || Members == null || name == null)
            {
                return null;
            }
            for (int i = 0; i < Members.Count; i++)
            {
                if (string.Equals(Members[i].Key, name, StringComparison.Ordinal))
                {
                    return Members[i].Value;
                }
            }
            for (int i = 0; i < Members.Count; i++)
            {
                if (string.Equals(Members[i].Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return Members[i].Value;
                }
            }
            return null;
        }

        public void Set(string name, JsoncNode value)
        {
            if (Kind != JsoncKind.Object || Members == null || name == null)
            {
                return;
            }
            for (int i = 0; i < Members.Count; i++)
            {
                if (string.Equals(Members[i].Key, name, StringComparison.Ordinal))
                {
                    Members[i] = new KeyValuePair<string, JsoncNode>(name, value);
                    return;
                }
            }
            Members.Add(new KeyValuePair<string, JsoncNode>(name, value));
        }

        public bool Remove(string name)
        {
            if (Kind != JsoncKind.Object || Members == null || name == null)
            {
                return false;
            }
            for (int i = 0; i < Members.Count; i++)
            {
                if (string.Equals(Members[i].Key, name, StringComparison.Ordinal))
                {
                    Members.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        public bool RemoveIgnoreCase(string name)
        {
            if (Kind != JsoncKind.Object || Members == null || name == null)
            {
                return false;
            }
            bool removed = false;
            for (int i = Members.Count - 1; i >= 0; i--)
            {
                if (string.Equals(Members[i].Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    Members.RemoveAt(i);
                    removed = true;
                }
            }
            return removed;
        }
    }

    internal sealed class JsoncParser
    {
        private readonly string _text;
        private int _pos;

        private JsoncParser(string text)
        {
            _text = text != null ? text : string.Empty;
            _pos = 0;
        }

        public static JsoncNode Parse(string text)
        {
            JsoncParser p = new JsoncParser(text);
            p.SkipTrivia();
            JsoncNode node = p.ParseValue();
            p.SkipTrivia();
            if (p._pos < p._text.Length)
            {
                throw new FormatException("JSON 末尾存在多余内容");
            }
            return node;
        }

        private void SkipTrivia()
        {
            while (_pos < _text.Length)
            {
                char c = _text[_pos];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '﻿')
                {
                    _pos++;
                    continue;
                }
                if (c == '/' && _pos + 1 < _text.Length)
                {
                    char n = _text[_pos + 1];
                    if (n == '/')
                    {
                        _pos += 2;
                        while (_pos < _text.Length && _text[_pos] != '\n')
                        {
                            _pos++;
                        }
                        continue;
                    }
                    if (n == '*')
                    {
                        _pos += 2;
                        while (_pos + 1 < _text.Length && !(_text[_pos] == '*' && _text[_pos + 1] == '/'))
                        {
                            _pos++;
                        }
                        _pos = Math.Min(_text.Length, _pos + 2);
                        continue;
                    }
                }
                break;
            }
        }

        private JsoncNode ParseValue()
        {
            SkipTrivia();
            if (_pos >= _text.Length)
            {
                throw new FormatException("JSON 意外结束");
            }
            char c = _text[_pos];
            if (c == '{')
            {
                return ParseObject();
            }
            if (c == '[')
            {
                return ParseArray();
            }
            if (c == '"')
            {
                return JsoncNode.NewString(ParseString());
            }
            if (c == 't' && Matches("true"))
            {
                _pos += 4;
                return JsoncNode.NewBool(true);
            }
            if (c == 'f' && Matches("false"))
            {
                _pos += 5;
                return JsoncNode.NewBool(false);
            }
            if (c == 'n' && Matches("null"))
            {
                _pos += 4;
                JsoncNode n = new JsoncNode();
                n.Kind = JsoncKind.Null;
                return n;
            }
            return ParseNumber();
        }

        private bool Matches(string literal)
        {
            if (_pos + literal.Length > _text.Length)
            {
                return false;
            }
            return string.Compare(_text, _pos, literal, 0, literal.Length, StringComparison.Ordinal) == 0;
        }

        private JsoncNode ParseObject()
        {
            JsoncNode node = JsoncNode.NewObject();
            _pos++; // '{'
            while (true)
            {
                SkipTrivia();
                if (_pos >= _text.Length)
                {
                    throw new FormatException("对象未闭合");
                }
                if (_text[_pos] == '}')
                {
                    _pos++;
                    return node;
                }
                if (_text[_pos] != '"')
                {
                    throw new FormatException("对象键必须是字符串");
                }
                string key = ParseString();
                SkipTrivia();
                if (_pos >= _text.Length || _text[_pos] != ':')
                {
                    throw new FormatException("对象键后缺少冒号");
                }
                _pos++;
                JsoncNode value = ParseValue();
                node.Members.Add(new KeyValuePair<string, JsoncNode>(key, value));
                SkipTrivia();
                if (_pos < _text.Length && _text[_pos] == ',')
                {
                    _pos++;
                    continue;
                }
                if (_pos < _text.Length && _text[_pos] == '}')
                {
                    _pos++;
                    return node;
                }
                throw new FormatException("对象成员后缺少逗号或右花括号");
            }
        }

        private JsoncNode ParseArray()
        {
            JsoncNode node = JsoncNode.NewArray();
            _pos++; // '['
            while (true)
            {
                SkipTrivia();
                if (_pos >= _text.Length)
                {
                    throw new FormatException("数组未闭合");
                }
                if (_text[_pos] == ']')
                {
                    _pos++;
                    return node;
                }
                JsoncNode value = ParseValue();
                node.Items.Add(value);
                SkipTrivia();
                if (_pos < _text.Length && _text[_pos] == ',')
                {
                    _pos++;
                    continue;
                }
                if (_pos < _text.Length && _text[_pos] == ']')
                {
                    _pos++;
                    return node;
                }
                throw new FormatException("数组元素后缺少逗号或右方括号");
            }
        }

        private string ParseString()
        {
            _pos++; // opening quote
            int start = _pos;
            StringBuilder sb = null;
            while (_pos < _text.Length)
            {
                char c = _text[_pos++];
                if (c == '"')
                {
                    if (sb == null)
                    {
                        return _text.Substring(start, _pos - start - 1);
                    }
                    return sb.ToString();
                }
                if (c != '\\')
                {
                    if (sb != null)
                    {
                        sb.Append(c);
                    }
                    continue;
                }
                if (sb == null)
                {
                    sb = new StringBuilder((_pos - start) + 16);
                    sb.Append(_text, start, _pos - start - 1);
                }
                if (_pos >= _text.Length)
                {
                    break;
                }
                char e = _text[_pos++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (_pos + 4 > _text.Length)
                        {
                            throw new FormatException("Unicode 转义不完整");
                        }
                        string hex = _text.Substring(_pos, 4);
                        int code;
                        if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                        {
                            throw new FormatException("Unicode 转义非法");
                        }
                        sb.Append((char)code);
                        _pos += 4;
                        break;
                    default:
                        throw new FormatException("非法转义字符: \\" + e);
                }
            }
            throw new FormatException("字符串未闭合");
        }

        private JsoncNode ParseNumber()
        {
            int start = _pos;
            while (_pos < _text.Length)
            {
                char c = _text[_pos];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                {
                    _pos++;
                    continue;
                }
                break;
            }
            if (_pos == start)
            {
                throw new FormatException("无法识别的 JSON 值");
            }
            string raw = _text.Substring(start, _pos - start);
            double d;
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
            {
                throw new FormatException("非法数字: " + raw);
            }
            JsoncNode n = new JsoncNode();
            n.Kind = JsoncKind.Number;
            n.NumberText = raw;
            return n;
        }
    }

    internal static class JsoncWriter
    {
        public static string Serialize(JsoncNode node)
        {
            StringBuilder sb = new StringBuilder(2048);
            WriteValue(sb, node, 0);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, JsoncNode node, int indent)
        {
            if (node == null)
            {
                sb.Append("null");
                return;
            }
            switch (node.Kind)
            {
                case JsoncKind.Null:
                    sb.Append("null");
                    break;
                case JsoncKind.Bool:
                    sb.Append(node.BoolValue ? "true" : "false");
                    break;
                case JsoncKind.Number:
                    sb.Append(string.IsNullOrEmpty(node.NumberText) ? "0" : node.NumberText);
                    break;
                case JsoncKind.String:
                    WriteString(sb, node.StringValue);
                    break;
                case JsoncKind.Array:
                    WriteArray(sb, node, indent);
                    break;
                case JsoncKind.Object:
                    WriteObject(sb, node, indent);
                    break;
                default:
                    sb.Append("null");
                    break;
            }
        }

        private static void WriteArray(StringBuilder sb, JsoncNode node, int indent)
        {
            List<JsoncNode> items = node.Items;
            if (items == null || items.Count == 0)
            {
                sb.Append("[]");
                return;
            }
            sb.Append("[\n");
            for (int i = 0; i < items.Count; i++)
            {
                sb.Append(' ', indent + 2);
                WriteValue(sb, items[i], indent + 2);
                if (i < items.Count - 1)
                {
                    sb.Append(',');
                }
                sb.Append('\n');
            }
            sb.Append(' ', indent);
            sb.Append(']');
        }

        private static void WriteObject(StringBuilder sb, JsoncNode node, int indent)
        {
            List<KeyValuePair<string, JsoncNode>> members = node.Members;
            if (members == null || members.Count == 0)
            {
                sb.Append("{}");
                return;
            }
            sb.Append("{\n");
            for (int i = 0; i < members.Count; i++)
            {
                sb.Append(' ', indent + 2);
                WriteString(sb, members[i].Key);
                sb.Append(": ");
                WriteValue(sb, members[i].Value, indent + 2);
                if (i < members.Count - 1)
                {
                    sb.Append(',');
                }
                sb.Append('\n');
            }
            sb.Append(' ', indent);
            sb.Append('}');
        }

        private static void WriteString(StringBuilder sb, string value)
        {
            sb.Append('"');
            if (value != null)
            {
                for (int i = 0; i < value.Length; i++)
                {
                    char c = value[i];
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\b': sb.Append("\\b"); break;
                        case '\f': sb.Append("\\f"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < ' ')
                            {
                                sb.Append("\\u");
                                sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                            }
                            else
                            {
                                sb.Append(c);
                            }
                            break;
                    }
                }
            }
            sb.Append('"');
        }
    }

    // =====================================================================================
    //  Shared paths / small helpers
    // =====================================================================================
    internal static class AntigravityPaths
    {
        public const string ClientExeName = "Antigravity.exe";
        public const string DllFileName = "version.dll";
        public const string ConfigFileName = "config.json";

        public static string UserProfileDir
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); }
        }

        public static string StorageRoot
        {
            get { return Path.Combine(UserProfileDir, ".gemini", "antigravity-proxy"); }
        }

        public static string StorageDirClient
        {
            get { return Path.Combine(StorageRoot, "config-backups", "client"); }
        }

        public static string BackupDir
        {
            get { return Path.Combine(StorageDirClient, "backups"); }
        }

        public static string LastGoodPath
        {
            get { return Path.Combine(StorageDirClient, "last-good-config.json"); }
        }

        public static string PatchGuardDir
        {
            get { return Path.Combine(StorageRoot, "patch-guard"); }
        }

        public static string PatchGuardSnapshotPath
        {
            get { return Path.Combine(PatchGuardDir, "config.json"); }
        }
    }

    internal static class AntigravityDefaults
    {
        private const string ConfigTemplate = @"{
  ""_comment"": ""Antigravity-Proxy 配置文件"",
  ""_version"": ""1.7"",
  ""_build"": {
    ""date"": ""__DATE__"",
    ""config"": ""Release"",
    ""arch"": ""__ARCH__""
  },
  ""log_level"": ""info"",
  ""proxy"": {
    ""host"": ""127.0.0.1"",
    ""port"": 7890,
    ""type"": ""socks5"",
    ""username"": """",
    ""password"": """"
  },
  ""fake_ip"": {
    ""enabled"": true,
    ""cidr"": ""198.18.0.0/15""
  },
  ""timeout"": {
    ""connect"": 5000,
    ""send"": 5000,
    ""recv"": 5000
  },
  ""updates"": {
    ""enabled"": false,
    ""check_delay_ms"": 15000,
    ""timeout_ms"": 5000,
    ""notify_once"": true,
    ""allow_insecure_mirrors"": true,
    ""mirrors"": [
      ""https://wget.la/"",
      ""https://rapidgit.jjda.de5.net/"",
      ""https://fastgit.cc/"",
      ""https://gitproxy.mrhjx.cn/"",
      ""https://github.boki.moe/"",
      ""https://github.ednovas.xyz/""
    ]
  },
  ""traffic_logging"": false,
  ""diagnostics"": {
    ""agent_ip_probe"": false
  },
  ""ui"": {
    ""client_hook"": true,
    ""client_hook_mode"": ""asar""
  },
  ""child_injection"": true,
  ""child_injection_mode"": ""filtered"",
  ""child_injection_exclude"": [],
  ""target_processes"": [
    ""agy.exe"",
    ""language_server.exe"",
    ""language_server_windows"",
    ""Antigravity.exe"",
    ""Antigravity IDE.exe"",
    ""node.exe""
  ],
  ""proxy_rules"": {
    ""allowed_ports"": [
      80,
      443
    ],
    ""dns_mode"": ""direct"",
    ""ipv6_mode"": ""proxy"",
    ""udp_mode"": ""auto"",
    ""udp_fallback"": ""block"",
    ""routing"": {
      ""enabled"": true,
      ""priority_mode"": ""order"",
      ""default_action"": ""proxy"",
      ""use_default_private"": true,
      ""rules"": []
    }
  }
}
";

        public static string BuildDefaultConfigJson(string arch)
        {
            string a = string.Equals(arch, "x86", StringComparison.OrdinalIgnoreCase) ? "x86" : "x64";
            string date = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            return ConfigTemplate.Replace("__DATE__", date).Replace("__ARCH__", a);
        }

        public static JsoncNode BuildDefaultConfigNode(string arch)
        {
            return JsoncParser.Parse(BuildDefaultConfigJson(arch));
        }
    }

    internal enum AntigravityDllStatus
    {
        NoPayload,
        Missing,
        Same,
        Different
    }

    internal sealed class AntigravityPatchStatus
    {
        public string ClientDir;
        public string ExePath;
        public string DllPath;
        public string ConfigPath;
        public bool DllExists;
        public bool ConfigExists;
        public AntigravityDllStatus DllStatus;
        public string InstalledSha;
        public string PayloadSha;
        public int? ExeMachine;
        public int? DllMachine;
        public int RunningPid;
        public bool? DllLoaded;
        public bool ConfigValid;
        public string ConfigError;

        public bool NeedsPatch
        {
            get { return !DllExists || !ConfigExists; }
        }
    }

    internal sealed class AntigravityDeployResult
    {
        public bool Ok;
        public List<string> Restored = new List<string>();
        public string Reason;
        public string Error;
    }

    internal sealed class AntigravityUpdateResult
    {
        public bool Ok;
        public bool Changed;
        public string BackupPath;
        public string Reason;
        public string Error;
    }

    // =====================================================================================
    //  Client & patch manager
    // =====================================================================================
    internal sealed class AntigravityProxyManager
    {
        public const string PayloadResourceName = "ProxyGuard.payload.version.dll.deflate";
        private const string LegacyPayloadResourceName = "ProxyGuard.payload.version.dll";
        private const int MaxMetaCacheEntries = 8;

        private sealed class CachedFileMeta
        {
            public long LastWriteTicks;
            public long Length;
            public bool HasSha;
            public string Sha256;
            public bool HasMachine;
            public int? PeMachine;
        }

        private sealed class CachedConfigValidation
        {
            public long LastWriteTicks;
            public long Length;
            public bool Valid;
            public string Error;
        }

        private static readonly object PayloadLock = new object();
        private static bool _payloadMetaLoaded;
        private static bool _payloadAvailable;
        private static string _payloadSha;
        private static int? _payloadMachine;

        private static readonly object MetaCacheLock = new object();
        private static readonly Dictionary<string, CachedFileMeta> FileMetaCache =
            new Dictionary<string, CachedFileMeta>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, CachedConfigValidation> ConfigValidationCache =
            new Dictionary<string, CachedConfigValidation>(StringComparer.OrdinalIgnoreCase);

        private static Stream OpenPayloadStream()
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            Stream compressed = asm.GetManifestResourceStream(PayloadResourceName);
            if (compressed != null)
            {
                try
                {
                    return new DeflateStream(compressed, CompressionMode.Decompress, false);
                }
                catch
                {
                    compressed.Dispose();
                    throw;
                }
            }
            return asm.GetManifestResourceStream(LegacyPayloadResourceName);
        }

        private static void EnsurePayloadMetadata()
        {
            lock (PayloadLock)
            {
                if (_payloadMetaLoaded)
                {
                    return;
                }
                _payloadMetaLoaded = true;
                _payloadAvailable = false;
                _payloadSha = null;
                _payloadMachine = null;
                try
                {
                    using (Stream s = OpenPayloadStream())
                    {
                        if (s == null)
                        {
                            return;
                        }
                        byte[] buf = new byte[16384];
                        byte[] head = new byte[4096];
                        int headLen = 0;
                        using (SHA256 sha = SHA256.Create())
                        {
                            int n;
                            while ((n = s.Read(buf, 0, buf.Length)) > 0)
                            {
                                if (headLen < head.Length)
                                {
                                    int copy = Math.Min(n, head.Length - headLen);
                                    Buffer.BlockCopy(buf, 0, head, headLen, copy);
                                    headLen += copy;
                                }
                                sha.TransformBlock(buf, 0, n, null, 0);
                            }
                            sha.TransformFinalBlock(new byte[0], 0, 0);
                            _payloadSha = BytesToHex(sha.Hash);
                        }
                        _payloadMachine = ReadPeMachine(head, headLen);
                        _payloadAvailable = !string.IsNullOrEmpty(_payloadSha);
                    }
                }
                catch
                {
                    _payloadAvailable = false;
                    _payloadSha = null;
                    _payloadMachine = null;
                }
            }
        }

        private static bool TryWritePayloadToTempFile(string tempPath, out string writtenSha)
        {
            writtenSha = null;
            using (Stream s = OpenPayloadStream())
            {
                if (s == null)
                {
                    return false;
                }
                byte[] buf = new byte[16384];
                using (FileStream fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (SHA256 sha = SHA256.Create())
                {
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0)
                    {
                        fs.Write(buf, 0, n);
                        sha.TransformBlock(buf, 0, n, null, 0);
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    writtenSha = BytesToHex(sha.Hash);
                }
            }
            return true;
        }

        public static byte[] GetPayloadBytes()
        {
            try
            {
                using (Stream s = OpenPayloadStream())
                {
                    if (s == null)
                    {
                        return null;
                    }
                    using (MemoryStream ms = new MemoryStream())
                    {
                        byte[] buf = new byte[16384];
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            ms.Write(buf, 0, n);
                        }
                        return ms.ToArray();
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        public static string GetPayloadSha()
        {
            EnsurePayloadMetadata();
            lock (PayloadLock)
            {
                return _payloadAvailable ? _payloadSha : null;
            }
        }

        public static int? GetPayloadMachine()
        {
            EnsurePayloadMetadata();
            lock (PayloadLock)
            {
                return _payloadAvailable ? _payloadMachine : null;
            }
        }

        public static List<string> FindClientDirs()
        {
            List<string> result = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            AddClientDirCandidate(result, seen, Path.Combine(localAppData, "Programs", "antigravity"));
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(programFiles))
            {
                AddClientDirCandidate(result, seen, Path.Combine(programFiles, "Antigravity"));
            }
            return result;
        }

        private static void AddClientDirCandidate(List<string> result, HashSet<string> seen, string dir)
        {
            if (string.IsNullOrEmpty(dir))
            {
                return;
            }
            string key;
            try
            {
                key = Path.GetFullPath(dir).TrimEnd('\\', '/');
            }
            catch
            {
                key = dir;
            }
            if (!seen.Add(key))
            {
                return;
            }
            try
            {
                if (File.Exists(Path.Combine(key, AntigravityPaths.ClientExeName)))
                {
                    result.Add(key);
                }
            }
            catch
            {
            }
        }

        public static bool IsClientDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                return false;
            }
            try
            {
                return File.Exists(Path.Combine(dir, AntigravityPaths.ClientExeName));
            }
            catch
            {
                return false;
            }
        }

        public string ResolveClientDir(string savedDir)
        {
            if (!string.IsNullOrWhiteSpace(savedDir))
            {
                string trimmed = savedDir.Trim().Trim('"');
                if (IsClientDir(trimmed))
                {
                    return Path.GetFullPath(trimmed);
                }
            }
            List<string> detected = FindClientDirs();
            return detected.Count > 0 ? detected[0] : null;
        }

        internal static bool TryGetFileStamp(string path, out long writeTicks, out long length)
        {
            writeTicks = 0;
            length = -1;
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            try
            {
                FileInfo fi = new FileInfo(path);
                if (!fi.Exists)
                {
                    return false;
                }
                writeTicks = fi.LastWriteTimeUtc.Ticks;
                length = fi.Length;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static int? GetCachedPeMachine(string path)
        {
            long writeTicks;
            long length;
            if (!TryGetFileStamp(path, out writeTicks, out length))
            {
                return null;
            }
            lock (MetaCacheLock)
            {
                CachedFileMeta entry;
                if (FileMetaCache.TryGetValue(path, out entry) &&
                    entry.LastWriteTicks == writeTicks &&
                    entry.Length == length &&
                    entry.HasMachine)
                {
                    return entry.PeMachine;
                }
            }
            int? machine = ReadPeMachine(path);
            lock (MetaCacheLock)
            {
                if (FileMetaCache.Count >= MaxMetaCacheEntries && !FileMetaCache.ContainsKey(path))
                {
                    FileMetaCache.Clear();
                }
                CachedFileMeta entry;
                if (!FileMetaCache.TryGetValue(path, out entry) ||
                    entry.LastWriteTicks != writeTicks ||
                    entry.Length != length)
                {
                    entry = new CachedFileMeta { LastWriteTicks = writeTicks, Length = length };
                    FileMetaCache[path] = entry;
                }
                entry.HasMachine = true;
                entry.PeMachine = machine;
            }
            return machine;
        }

        private static void GetCachedSha256AndMachine(string path, out string sha, out int? machine)
        {
            sha = null;
            machine = null;
            long writeTicks;
            long length;
            if (!TryGetFileStamp(path, out writeTicks, out length))
            {
                return;
            }
            lock (MetaCacheLock)
            {
                CachedFileMeta entry;
                if (FileMetaCache.TryGetValue(path, out entry) &&
                    entry.LastWriteTicks == writeTicks &&
                    entry.Length == length &&
                    entry.HasSha &&
                    entry.HasMachine)
                {
                    sha = entry.Sha256;
                    machine = entry.PeMachine;
                    return;
                }
            }
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (SHA256 hasher = SHA256.Create())
                {
                    byte[] buf = new byte[16384];
                    byte[] head = new byte[4096];
                    int headLen = 0;
                    int n;
                    while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (headLen < head.Length)
                        {
                            int copy = Math.Min(n, head.Length - headLen);
                            Buffer.BlockCopy(buf, 0, head, headLen, copy);
                            headLen += copy;
                        }
                        hasher.TransformBlock(buf, 0, n, null, 0);
                    }
                    hasher.TransformFinalBlock(new byte[0], 0, 0);
                    sha = BytesToHex(hasher.Hash);
                    machine = ReadPeMachine(head, headLen);
                }
            }
            catch
            {
                sha = null;
                machine = null;
            }
            lock (MetaCacheLock)
            {
                if (FileMetaCache.Count >= MaxMetaCacheEntries && !FileMetaCache.ContainsKey(path))
                {
                    FileMetaCache.Clear();
                }
                FileMetaCache[path] = new CachedFileMeta
                {
                    LastWriteTicks = writeTicks,
                    Length = length,
                    HasSha = true,
                    Sha256 = sha,
                    HasMachine = true,
                    PeMachine = machine
                };
            }
        }

        private static bool GetCachedConfigValidation(string clientDir, string configPath, out string error)
        {
            error = null;
            long writeTicks;
            long length;
            if (!TryGetFileStamp(configPath, out writeTicks, out length))
            {
                error = "文件不存在";
                return false;
            }
            lock (MetaCacheLock)
            {
                CachedConfigValidation entry;
                if (ConfigValidationCache.TryGetValue(configPath, out entry) &&
                    entry.LastWriteTicks == writeTicks &&
                    entry.Length == length)
                {
                    error = entry.Error;
                    return entry.Valid;
                }
            }
            AntigravityConfigStore store = new AntigravityConfigStore(clientDir);
            bool valid = store.Validate(out error);
            lock (MetaCacheLock)
            {
                if (ConfigValidationCache.Count >= MaxMetaCacheEntries && !ConfigValidationCache.ContainsKey(configPath))
                {
                    ConfigValidationCache.Clear();
                }
                ConfigValidationCache[configPath] = new CachedConfigValidation
                {
                    LastWriteTicks = writeTicks,
                    Length = length,
                    Valid = valid,
                    Error = error
                };
            }
            return valid;
        }

        public AntigravityPatchStatus GetStatus(string clientDir)
        {
            return GetStatus(clientDir, null, null);
        }

        public AntigravityPatchStatus GetStatus(string clientDir, List<int> prefetchedPids, HashSet<int> verifiedLoadedPids)
        {
            AntigravityPatchStatus st = new AntigravityPatchStatus();
            st.ClientDir = clientDir;
            if (string.IsNullOrEmpty(clientDir))
            {
                st.DllStatus = AntigravityDllStatus.Missing;
                return st;
            }

            st.ExePath = Path.Combine(clientDir, AntigravityPaths.ClientExeName);
            st.DllPath = Path.Combine(clientDir, AntigravityPaths.DllFileName);
            st.ConfigPath = Path.Combine(clientDir, AntigravityPaths.ConfigFileName);
            st.DllExists = SafeFileExists(st.DllPath);
            st.ConfigExists = SafeFileExists(st.ConfigPath);
            st.PayloadSha = GetPayloadSha();
            st.ExeMachine = GetCachedPeMachine(st.ExePath);

            if (st.DllExists)
            {
                string installedSha;
                int? dllMachine;
                GetCachedSha256AndMachine(st.DllPath, out installedSha, out dllMachine);
                st.InstalledSha = installedSha;
                st.DllMachine = dllMachine;
            }

            if (string.IsNullOrEmpty(st.PayloadSha))
            {
                st.DllStatus = AntigravityDllStatus.NoPayload;
            }
            else if (!st.DllExists)
            {
                st.DllStatus = AntigravityDllStatus.Missing;
            }
            else
            {
                st.DllStatus = string.Equals(st.InstalledSha, st.PayloadSha, StringComparison.OrdinalIgnoreCase)
                    ? AntigravityDllStatus.Same
                    : AntigravityDllStatus.Different;
            }

            if (st.ConfigExists)
            {
                string cfgErr;
                st.ConfigValid = GetCachedConfigValidation(clientDir, st.ConfigPath, out cfgErr);
                st.ConfigError = cfgErr;
            }

            List<int> pids = prefetchedPids != null ? prefetchedPids : FindClientPids(clientDir);
            if (pids.Count > 0)
            {
                int pid = pids[0];
                st.RunningPid = pid;
                if (verifiedLoadedPids != null && verifiedLoadedPids.Contains(pid))
                {
                    st.DllLoaded = true;
                }
                else
                {
                    bool? loaded = CheckModuleLoaded(pid, st.DllPath);
                    st.DllLoaded = loaded;
                    if (loaded == true && verifiedLoadedPids != null)
                    {
                        verifiedLoadedPids.Add(pid);
                    }
                }
            }
            return st;
        }

        public List<int> FindClientPids(string clientDir)
        {
            List<int> pids = new List<int>();
            if (string.IsNullOrEmpty(clientDir))
            {
                return pids;
            }
            string exePath;
            try
            {
                exePath = Path.GetFullPath(Path.Combine(clientDir, AntigravityPaths.ClientExeName));
            }
            catch
            {
                return pids;
            }

            Process[] procs;
            try
            {
                procs = Process.GetProcessesByName("Antigravity");
            }
            catch
            {
                return pids;
            }
            for (int i = 0; i < procs.Length; i++)
            {
                Process p = procs[i];
                try
                {
                    string image = null;
                    try
                    {
                        image = p.MainModule != null ? p.MainModule.FileName : null;
                    }
                    catch
                    {
                        image = null;
                    }
                    if (!string.IsNullOrEmpty(image) && string.Equals(image, exePath, StringComparison.OrdinalIgnoreCase))
                    {
                        pids.Add(p.Id);
                    }
                }
                finally
                {
                    p.Dispose();
                }
            }
            return pids;
        }

        public bool? CheckModuleLoaded(int pid, string dllPath)
        {
            if (pid <= 0 || string.IsNullOrEmpty(dllPath))
            {
                return null;
            }
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    ProcessModuleCollection modules = p.Modules;
                    for (int i = 0; i < modules.Count; i++)
                    {
                        string file = null;
                        try
                        {
                            file = modules[i].FileName;
                        }
                        catch
                        {
                            file = null;
                        }
                        if (!string.IsNullOrEmpty(file) && string.Equals(file, dllPath, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                    return false;
                }
            }
            catch
            {
                return null;
            }
        }

        public AntigravityDeployResult DeployOrRepair(string clientDir)
        {
            AntigravityDeployResult res = new AntigravityDeployResult();
            if (string.IsNullOrEmpty(clientDir))
            {
                res.Reason = "noClientDir";
                res.Error = "未找到 Antigravity 客户端目录";
                return res;
            }

            AntigravityPatchStatus st = GetStatus(clientDir);
            bool needDll = !st.DllExists;
            string expectedDllSha = null;
            if (needDll)
            {
                expectedDllSha = GetPayloadSha();
                if (string.IsNullOrEmpty(expectedDllSha))
                {
                    res.Reason = "noDllSource";
                    return res;
                }
                int? dllMachine = GetPayloadMachine();
                if (st.ExeMachine == null || dllMachine == null || st.ExeMachine.Value != dllMachine.Value)
                {
                    res.Reason = "archMismatch";
                    res.Error = "exe=" + FormatMachine(st.ExeMachine) + ", dll=" + FormatMachine(dllMachine);
                    return res;
                }
            }

            byte[] configBytes = null;
            if (!st.ConfigExists)
            {
                configBytes = LoadConfigSourceBytes(st);
                if (configBytes == null)
                {
                    res.Reason = "noConfigSource";
                    return res;
                }
            }

            try
            {
                if (needDll)
                {
                    AtomicWritePayloadNew(st.DllPath, expectedDllSha);
                    res.Restored.Add(AntigravityPaths.DllFileName);
                }
                if (configBytes != null)
                {
                    AtomicWriteNew(st.ConfigPath, configBytes, Sha256Hex(configBytes));
                    res.Restored.Add(AntigravityPaths.ConfigFileName);
                }
                res.Ok = true;
            }
            catch (Exception ex)
            {
                res.Reason = "io";
                res.Error = ex.Message;
            }
            return res;
        }

        private byte[] LoadConfigSourceBytes(AntigravityPatchStatus st)
        {
            string[] sources = new string[]
            {
                AntigravityPaths.PatchGuardSnapshotPath,
                AntigravityPaths.LastGoodPath
            };
            for (int i = 0; i < sources.Length; i++)
            {
                try
                {
                    if (!File.Exists(sources[i]))
                    {
                        continue;
                    }
                    string text = File.ReadAllText(sources[i], Encoding.UTF8);
                    JsoncNode node = JsoncParser.Parse(StripBom(text));
                    if (node != null && node.Kind == JsoncKind.Object)
                    {
                        return Encoding.UTF8.GetBytes(StripBom(text));
                    }
                }
                catch
                {
                }
            }
            string arch = MachineToArch(st.ExeMachine);
            return Encoding.UTF8.GetBytes(AntigravityDefaults.BuildDefaultConfigJson(arch));
        }

        public AntigravityUpdateResult UpdateDll(string clientDir)
        {
            AntigravityUpdateResult res = new AntigravityUpdateResult();
            if (string.IsNullOrEmpty(clientDir))
            {
                res.Reason = "noClientDir";
                res.Error = "未找到 Antigravity 客户端目录";
                return res;
            }

            AntigravityPatchStatus st = GetStatus(clientDir);
            string expectedSha = GetPayloadSha();
            if (string.IsNullOrEmpty(expectedSha))
            {
                res.Reason = "noDllSource";
                return res;
            }
            if (st.DllStatus == AntigravityDllStatus.Same)
            {
                res.Ok = true;
                res.Changed = false;
                return res;
            }

            int? dllMachine = GetPayloadMachine();
            if (st.ExeMachine == null || dllMachine == null || st.ExeMachine.Value != dllMachine.Value)
            {
                res.Reason = "archMismatch";
                res.Error = "exe=" + FormatMachine(st.ExeMachine) + ", dll=" + FormatMachine(dllMachine);
                return res;
            }

            string tmp = st.DllPath + ".agp-" + Process.GetCurrentProcess().Id + "-" + DateTime.Now.Ticks + ".tmp";
            string oldPath = string.Empty;
            try
            {
                string writtenSha;
                if (!TryWritePayloadToTempFile(tmp, out writtenSha))
                {
                    res.Reason = "noDllSource";
                    return res;
                }
                if (!string.Equals(writtenSha, expectedSha, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Sha256HexFile(tmp), expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("SHA-256 校验失败");
                }

                if (st.DllExists)
                {
                    string stamp = DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                    string candidate = Path.Combine(clientDir, AntigravityPaths.DllFileName + ".agp-old-" + stamp);
                    int n = 1;
                    while (File.Exists(candidate))
                    {
                        candidate = Path.Combine(clientDir, AntigravityPaths.DllFileName + ".agp-old-" + stamp + "-" + n);
                        n++;
                    }
                    File.Move(st.DllPath, candidate);
                    oldPath = candidate;
                }

                try
                {
                    File.Move(tmp, st.DllPath);
                }
                catch
                {
                    if (oldPath.Length > 0)
                    {
                        try
                        {
                            File.Move(oldPath, st.DllPath);
                        }
                        catch
                        {
                        }
                    }
                    throw;
                }

                PruneOldDlls(clientDir);
                res.Ok = true;
                res.Changed = true;
                res.BackupPath = oldPath;
            }
            catch (Exception ex)
            {
                try
                {
                    if (File.Exists(tmp))
                    {
                        File.Delete(tmp);
                    }
                }
                catch
                {
                }
                res.Reason = "io";
                res.Error = ex.Message;
            }
            return res;
        }

        private static void PruneOldDlls(string clientDir)
        {
            try
            {
                string prefix = AntigravityPaths.DllFileName + ".agp-old-";
                string[] names = Directory.GetFiles(clientDir, prefix + "*");
                List<string> list = new List<string>(names);
                list.Sort(StringComparer.OrdinalIgnoreCase);
                int keep = 3;
                for (int i = 0; i < list.Count - keep; i++)
                {
                    try
                    {
                        File.Delete(list[i]);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        public void RestartClientAsync(string clientDir, Action<bool, string> completed)
        {
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                bool ok = false;
                string error = null;
                try
                {
                    if (string.IsNullOrEmpty(clientDir))
                    {
                        error = "未找到 Antigravity 客户端目录";
                    }
                    else
                    {
                        string exePath = Path.Combine(clientDir, AntigravityPaths.ClientExeName);
                        List<int> pids = FindClientPids(clientDir);
                        for (int i = 0; i < pids.Count; i++)
                        {
                            try
                            {
                                using (Process p = Process.GetProcessById(pids[i]))
                                {
                                    p.CloseMainWindow();
                                }
                            }
                            catch
                            {
                            }
                        }

                        Stopwatch sw = Stopwatch.StartNew();
                        while (sw.ElapsedMilliseconds < 30000)
                        {
                            if (FindClientPids(clientDir).Count == 0)
                            {
                                break;
                            }
                            Thread.Sleep(200);
                        }

                        if (FindClientPids(clientDir).Count > 0)
                        {
                            error = "客户端未在 30 秒内退出，请手动关闭后重试（不会强制结束进程）";
                        }
                        else
                        {
                            Thread.Sleep(800);
                            ProcessStartInfo psi = new ProcessStartInfo("explorer.exe", "\"" + exePath + "\"");
                            psi.UseShellExecute = false;
                            Process.Start(psi);
                            ok = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
                if (completed != null)
                {
                    try
                    {
                        completed(ok, error);
                    }
                    catch
                    {
                    }
                }
            });
        }

        // ------------------------------------------------------------------ static helpers
        public static int? ReadPeMachine(string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] head = new byte[4096];
                    int n = fs.Read(head, 0, head.Length);
                    return ReadPeMachine(head, n);
                }
            }
            catch
            {
                return null;
            }
        }

        public static int? ReadPeMachine(byte[] data)
        {
            return data != null ? ReadPeMachine(data, data.Length) : null;
        }

        private static int? ReadPeMachine(byte[] head, int n)
        {
            if (head == null || n < 0x40)
            {
                return null;
            }
            int peOffset = BitConverter.ToInt32(head, 0x3c);
            if (peOffset < 0 || peOffset + 6 > n)
            {
                return null;
            }
            if (BitConverter.ToInt32(head, peOffset) != 0x00004550)
            {
                return null;
            }
            return (int)BitConverter.ToUInt16(head, peOffset + 4);
        }

        public static string FormatMachine(int? machine)
        {
            return machine.HasValue ? ("0x" + machine.Value.ToString("x", CultureInfo.InvariantCulture)) : "unknown";
        }

        public static string MachineToArch(int? machine)
        {
            if (machine.HasValue && machine.Value == 0x014c)
            {
                return "x86";
            }
            return "x64";
        }

        private static string BytesToHex(byte[] hash)
        {
            if (hash == null)
            {
                return null;
            }
            StringBuilder sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        public static string Sha256Hex(byte[] data)
        {
            if (data == null)
            {
                return null;
            }
            using (SHA256 sha = SHA256.Create())
            {
                return BytesToHex(sha.ComputeHash(data));
            }
        }

        public static string Sha256HexFile(string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (SHA256 sha = SHA256.Create())
                {
                    return BytesToHex(sha.ComputeHash(fs));
                }
            }
            catch
            {
                return null;
            }
        }

        public static string StripBom(string text)
        {
            if (!string.IsNullOrEmpty(text) && text[0] == '﻿')
            {
                return text.Substring(1);
            }
            return text;
        }

        private static bool SafeFileExists(string path)
        {
            try
            {
                return !string.IsNullOrEmpty(path) && File.Exists(path);
            }
            catch
            {
                return false;
            }
        }

        public static void AtomicWritePayloadNew(string path, string expectedSha)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string tmp = path + ".agp-" + Process.GetCurrentProcess().Id + "-" + DateTime.Now.Ticks + ".tmp";
            try
            {
                string writtenSha;
                if (!TryWritePayloadToTempFile(tmp, out writtenSha))
                {
                    throw new IOException("内置的 version.dll 不可用");
                }
                if (!string.IsNullOrEmpty(expectedSha) &&
                    (!string.Equals(writtenSha, expectedSha, StringComparison.OrdinalIgnoreCase) ||
                     !string.Equals(Sha256HexFile(tmp), expectedSha, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new IOException("SHA-256 校验失败");
                }
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                File.Move(tmp, path);
            }
            catch
            {
                try
                {
                    if (File.Exists(tmp))
                    {
                        File.Delete(tmp);
                    }
                }
                catch
                {
                }
                throw;
            }
        }

        public static void AtomicWriteNew(string path, byte[] bytes, string expectedSha)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string tmp = path + ".agp-" + Process.GetCurrentProcess().Id + "-" + DateTime.Now.Ticks + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            try
            {
                if (!string.IsNullOrEmpty(expectedSha) &&
                    !string.Equals(Sha256HexFile(tmp), expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("SHA-256 校验失败");
                }
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                File.Move(tmp, path);
            }
            catch
            {
                try
                {
                    if (File.Exists(tmp))
                    {
                        File.Delete(tmp);
                    }
                }
                catch
                {
                }
                throw;
            }
        }
    }

    // =====================================================================================
    //  Antigravity config.json store (lossless edit of proxy.*)
    // =====================================================================================
    internal sealed class AntigravityProxySettings
    {
        public string Host;
        public int Port;
        public string Type;
        public string Username;
        public string Password;
        public bool Exists;
        public bool Valid;
        public string Error;

        public AntigravityProxySettings()
        {
            Host = "127.0.0.1";
            Port = 0;
            Type = "socks5";
            Username = string.Empty;
            Password = string.Empty;
        }
    }

    internal sealed class AntigravityConfigStore
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private const int MaxBackups = 10;

        private readonly string _configPath;

        public AntigravityConfigStore(string clientDir)
        {
            _configPath = string.IsNullOrEmpty(clientDir)
                ? string.Empty
                : Path.Combine(clientDir, AntigravityPaths.ConfigFileName);
        }

        public string ConfigPath
        {
            get { return _configPath; }
        }

        public static string NormalizeProxyType(string raw)
        {
            string s = raw != null ? raw.Trim().ToLowerInvariant() : string.Empty;
            if (s == "http" || s == "https")
            {
                return "http";
            }
            return "socks5";
        }

        public AntigravityProxySettings Read()
        {
            AntigravityProxySettings s = new AntigravityProxySettings();
            if (string.IsNullOrEmpty(_configPath) || !File.Exists(_configPath))
            {
                s.Exists = false;
                s.Valid = false;
                s.Error = "config.json 不存在";
                return s;
            }
            s.Exists = true;
            try
            {
                string text = AntigravityProxyManager.StripBom(File.ReadAllText(_configPath, Encoding.UTF8));
                JsoncNode root = JsoncParser.Parse(text);
                if (root == null || root.Kind != JsoncKind.Object)
                {
                    s.Valid = false;
                    s.Error = "config.json 顶层不是对象";
                    return s;
                }
                s.Valid = true;
                JsoncNode proxy = root.Get("proxy");
                if (proxy != null && proxy.Kind == JsoncKind.Object)
                {
                    JsoncNode host = proxy.Get("host");
                    if (host != null && host.Kind == JsoncKind.String && host.StringValue.Trim().Length > 0)
                    {
                        s.Host = host.StringValue.Trim();
                    }
                    JsoncNode port = proxy.Get("port");
                    int p;
                    if (port != null && TryGetInt(port, out p) && p >= 0 && p <= 65535)
                    {
                        s.Port = p;
                    }
                    JsoncNode type = proxy.Get("type");
                    if (type != null && type.Kind == JsoncKind.String)
                    {
                        s.Type = NormalizeProxyType(type.StringValue);
                    }
                    JsoncNode user = proxy.Get("username");
                    if (user != null && user.Kind == JsoncKind.String)
                    {
                        s.Username = user.StringValue;
                    }
                    JsoncNode pass = proxy.Get("password");
                    if (pass != null && pass.Kind == JsoncKind.String)
                    {
                        s.Password = pass.StringValue;
                    }
                }
            }
            catch (Exception ex)
            {
                s.Valid = false;
                s.Error = ex.Message;
            }
            return s;
        }

        public bool Validate(out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(_configPath) || !File.Exists(_configPath))
            {
                error = "config.json 不存在";
                return false;
            }
            try
            {
                string text = AntigravityProxyManager.StripBom(File.ReadAllText(_configPath, Encoding.UTF8));
                JsoncNode root = JsoncParser.Parse(text);
                if (root == null || root.Kind != JsoncKind.Object)
                {
                    error = "config.json 顶层不是对象";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public bool SaveProxy(string host, int port, string type, string username, string password, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(_configPath))
            {
                error = "未指定 config.json 路径";
                return false;
            }
            if (port < 0 || port > 65535)
            {
                error = "端口需在 0-65535 之间（0 表示禁用代理）";
                return false;
            }
            string h = host != null ? host.Trim() : string.Empty;
            if (h.Length == 0)
            {
                error = "代理地址不能为空";
                return false;
            }

            JsoncNode root;
            if (File.Exists(_configPath))
            {
                try
                {
                    string text = AntigravityProxyManager.StripBom(File.ReadAllText(_configPath, Encoding.UTF8));
                    root = JsoncParser.Parse(text);
                }
                catch (Exception ex)
                {
                    error = "现有 config.json 无法解析，未写入: " + ex.Message;
                    return false;
                }
                if (root == null || root.Kind != JsoncKind.Object)
                {
                    error = "现有 config.json 顶层不是对象，未写入";
                    return false;
                }
            }
            else
            {
                string arch = AntigravityProxyManager.MachineToArch(
                    AntigravityProxyManager.ReadPeMachine(Path.Combine(Path.GetDirectoryName(_configPath), AntigravityPaths.ClientExeName)));
                root = AntigravityDefaults.BuildDefaultConfigNode(arch);
            }

            JsoncNode proxy = root.Get("proxy");
            if (proxy == null || proxy.Kind != JsoncKind.Object)
            {
                proxy = JsoncNode.NewObject();
                root.Set("proxy", proxy);
            }
            proxy.Set("host", JsoncNode.NewString(h));
            proxy.Set("port", JsoncNode.NewNumber(port));
            proxy.Set("type", JsoncNode.NewString(NormalizeProxyType(type)));
            proxy.Set("username", JsoncNode.NewString(username != null ? username : string.Empty));
            proxy.Set("password", JsoncNode.NewString(password != null ? password : string.Empty));

            return WriteDocument(root, out error);
        }

        public bool CreateDefault(out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(_configPath))
            {
                error = "未指定 config.json 路径";
                return false;
            }
            string dir = Path.GetDirectoryName(_configPath);
            string arch = AntigravityProxyManager.MachineToArch(
                AntigravityProxyManager.ReadPeMachine(Path.Combine(dir, AntigravityPaths.ClientExeName)));
            JsoncNode root = AntigravityDefaults.BuildDefaultConfigNode(arch);
            return WriteDocument(root, out error);
        }

        public bool WriteRaw(string text, out string error)
        {
            error = null;
            try
            {
                JsoncNode root = JsoncParser.Parse(AntigravityProxyManager.StripBom(text));
                if (root == null || root.Kind != JsoncKind.Object)
                {
                    error = "顶层不是对象";
                    return false;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            return WriteDocument(JsoncParser.Parse(AntigravityProxyManager.StripBom(text)), out error);
        }

        private bool WriteDocument(JsoncNode root, out string error)
        {
            error = null;
            try
            {
                string json = JsoncWriter.Serialize(root) + "\n";
                string dir = Path.GetDirectoryName(_configPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                BackupCurrent();
                AtomicReplace(_configPath, json);
                SaveLastGood(json);
                SavePatchGuardSnapshot(json);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public void SavePatchGuardSnapshot(string json)
        {
            try
            {
                string path = AntigravityPaths.PatchGuardSnapshotPath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                if (File.Exists(path))
                {
                    try
                    {
                        string existing = File.ReadAllText(path, Encoding.UTF8);
                        if (string.Equals(existing, json, StringComparison.Ordinal))
                        {
                            return;
                        }
                    }
                    catch
                    {
                    }
                }
                AtomicReplace(path, json);
            }
            catch
            {
            }
        }

        public void SaveLastGood(string json)
        {
            try
            {
                string path = AntigravityPaths.LastGoodPath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                AtomicReplace(path, json);
            }
            catch
            {
            }
        }

        public string BackupCurrent()
        {
            try
            {
                if (!File.Exists(_configPath))
                {
                    return null;
                }
                string dir = AntigravityPaths.BackupDir;
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                string stamp = DateTime.Now.ToString("yyyy-MM-ddTHH-mm-ss-fff", CultureInfo.InvariantCulture);
                string dst = Path.Combine(dir, "config-" + stamp + ".json");
                int n = 1;
                while (File.Exists(dst))
                {
                    dst = Path.Combine(dir, "config-" + stamp + "-" + n + ".json");
                    n++;
                }
                File.Copy(_configPath, dst, true);
                PruneBackups();
                return dst;
            }
            catch
            {
                return null;
            }
        }

        private static void PruneBackups()
        {
            try
            {
                string dir = AntigravityPaths.BackupDir;
                if (!Directory.Exists(dir))
                {
                    return;
                }
                string[] files = Directory.GetFiles(dir, "config-*.json");
                List<string> list = new List<string>(files);
                list.Sort(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < list.Count - MaxBackups; i++)
                {
                    try
                    {
                        File.Delete(list[i]);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        public List<string> ListBackups()
        {
            List<string> list = new List<string>();
            try
            {
                string dir = AntigravityPaths.BackupDir;
                if (!Directory.Exists(dir))
                {
                    return list;
                }
                string[] files = Directory.GetFiles(dir, "config-*.json");
                list.AddRange(files);
                list.Sort(StringComparer.OrdinalIgnoreCase);
                list.Reverse();
            }
            catch
            {
            }
            return list;
        }

        public bool RestoreLatestBackup(out string error)
        {
            error = null;
            List<string> backups = ListBackups();
            if (backups.Count == 0)
            {
                error = "没有可用的备份";
                return false;
            }
            try
            {
                string text = File.ReadAllText(backups[0], Encoding.UTF8);
                JsoncNode root = JsoncParser.Parse(AntigravityProxyManager.StripBom(text));
                if (root == null || root.Kind != JsoncKind.Object)
                {
                    error = "备份文件不是有效的配置对象";
                    return false;
                }
                return WriteDocument(root, out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static void AtomicReplace(string path, string text)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string tmp = path + ".agp-" + Process.GetCurrentProcess().Id + "-" + DateTime.Now.Ticks + ".tmp";
            File.WriteAllText(tmp, text, Utf8NoBom);
            try
            {
                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(tmp, path, null);
                        return;
                    }
                    catch
                    {
                        // Fall back to delete + move
                    }
                    File.Delete(path);
                }
                File.Move(tmp, path);
            }
            catch
            {
                try
                {
                    if (File.Exists(tmp))
                    {
                        File.Delete(tmp);
                    }
                }
                catch
                {
                }
                throw;
            }
        }

        private static bool TryGetInt(JsoncNode node, out int value)
        {
            value = 0;
            if (node == null)
            {
                return false;
            }
            if (node.Kind == JsoncKind.Number)
            {
                double d;
                if (double.TryParse(node.NumberText, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                {
                    value = (int)d;
                    return true;
                }
            }
            return false;
        }
    }

    // =====================================================================================
    //  Proxy probing (SOCKS5 RFC1928/1929 + HTTP CONNECT), pure TcpClient
    // =====================================================================================
    internal sealed class ProxyProbeResult
    {
        public bool Ok;
        public string Stage;
        public int LatencyMs;
        public string Message;
    }

    internal static class ProxyProber
    {
        public const string DefaultTargetHost = "www.gstatic.com";
        public const int DefaultTargetPort = 443;
        public const int DefaultTimeoutMs = 6000;

        public static ProxyProbeResult Probe(string host, int port, string type, string username, string password, int timeoutMs)
        {
            return Probe(host, port, type, username, password, timeoutMs, DefaultTargetHost, DefaultTargetPort);
        }

        public static ProxyProbeResult Probe(string host, int port, string type, string username, string password, int timeoutMs, string targetHost, int targetPort)
        {
            Stopwatch sw = Stopwatch.StartNew();
            if (timeoutMs <= 0)
            {
                timeoutMs = DefaultTimeoutMs;
            }
            if (string.IsNullOrWhiteSpace(host) || port <= 0 || port > 65535)
            {
                ProxyProbeResult cfg = new ProxyProbeResult();
                cfg.Ok = false;
                cfg.Stage = "config";
                cfg.LatencyMs = (int)sw.ElapsedMilliseconds;
                cfg.Message = port == 0 ? "代理已禁用（端口为 0）" : "代理地址或端口无效";
                return cfg;
            }

            TcpClient client = new TcpClient();
            string stage = "tcp";
            try
            {
                IAsyncResult ar = client.BeginConnect(host.Trim(), port, null, null);
                int wait = RemainingMs(sw, timeoutMs);
                if (!ar.AsyncWaitHandle.WaitOne(wait))
                {
                    return Fail(sw, "tcp", "连接 " + host + ":" + port + " 超时");
                }
                try
                {
                    client.EndConnect(ar);
                }
                catch (Exception ex)
                {
                    return Fail(sw, "tcp", "无法连接 " + host + ":" + port + "：" + DescribeSocketError(ex));
                }

                client.NoDelay = true;
                NetworkStream ns = client.GetStream();
                ns.ReadTimeout = Math.Max(500, RemainingMs(sw, timeoutMs));
                ns.WriteTimeout = Math.Max(500, RemainingMs(sw, timeoutMs));

                stage = "handshake";
                string t = AntigravityConfigStore.NormalizeProxyType(type);
                if (t == "http")
                {
                    return HttpConnect(ns, host.Trim(), port, username, password, targetHost, targetPort, sw, timeoutMs);
                }
                return Socks5Connect(ns, username, password, targetHost, targetPort, sw, timeoutMs);
            }
            catch (Exception ex)
            {
                return Fail(sw, stage, "代理探测失败：" + ex.Message);
            }
            finally
            {
                try
                {
                    client.Close();
                }
                catch
                {
                }
            }
        }

        public static bool TcpCheck(string host, int port, int timeoutMs)
        {
            if (string.IsNullOrWhiteSpace(host) || port <= 0 || port > 65535)
            {
                return false;
            }
            Stopwatch sw = Stopwatch.StartNew();
            TcpClient client = new TcpClient();
            try
            {
                IAsyncResult ar = client.BeginConnect(host.Trim(), port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs > 0 ? timeoutMs : 800))
                {
                    return false;
                }
                client.EndConnect(ar);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                try
                {
                    client.Close();
                }
                catch
                {
                }
            }
        }

        private static ProxyProbeResult Socks5Connect(
            NetworkStream ns,
            string username,
            string password,
            string targetHost,
            int targetPort,
            Stopwatch sw,
            int timeoutMs)
        {
            bool hasAuth = !string.IsNullOrEmpty(username) || !string.IsNullOrEmpty(password);
            byte[] greeting = hasAuth
                ? new byte[] { 0x05, 0x02, 0x00, 0x02 }
                : new byte[] { 0x05, 0x01, 0x00 };
            ns.Write(greeting, 0, greeting.Length);

            byte[] reply = new byte[2];
            if (!ReadExact(ns, reply, 2, sw, timeoutMs))
            {
                return Fail(sw, "handshake", "SOCKS5 握手响应超时");
            }
            if (reply[0] != 0x05)
            {
                return Fail(sw, "handshake", "目标端口不是 SOCKS5 代理");
            }
            if (reply[1] == 0xFF)
            {
                return Fail(sw, "handshake", hasAuth ? "代理拒绝了所有认证方式" : "代理要求认证，但未配置账号密码");
            }
            if (reply[1] == 0x02)
            {
                if (!hasAuth)
                {
                    return Fail(sw, "auth", "代理要求用户名密码认证");
                }
                byte[] u = Encoding.UTF8.GetBytes(username != null ? username : string.Empty);
                byte[] p = Encoding.UTF8.GetBytes(password != null ? password : string.Empty);
                if (u.Length > 255 || p.Length > 255)
                {
                    return Fail(sw, "auth", "账号或密码过长（上限 255 字节）");
                }
                byte[] authReq = new byte[3 + u.Length + p.Length];
                int idx = 0;
                authReq[idx++] = 0x01;
                authReq[idx++] = (byte)u.Length;
                Array.Copy(u, 0, authReq, idx, u.Length);
                idx += u.Length;
                authReq[idx++] = (byte)p.Length;
                Array.Copy(p, 0, authReq, idx, p.Length);
                ns.Write(authReq, 0, authReq.Length);

                byte[] authResp = new byte[2];
                if (!ReadExact(ns, authResp, 2, sw, timeoutMs))
                {
                    return Fail(sw, "auth", "认证响应超时");
                }
                if (authResp[1] != 0x00)
                {
                    return Fail(sw, "auth", "用户名或密码错误");
                }
            }
            else if (reply[1] != 0x00)
            {
                return Fail(sw, "handshake", "代理返回了不支持的认证方式");
            }

            byte[] hostBytes = Encoding.UTF8.GetBytes(targetHost);
            if (hostBytes.Length > 255)
            {
                return Fail(sw, "tunnel", "目标域名过长");
            }
            byte[] connectReq = new byte[7 + hostBytes.Length];
            int c = 0;
            connectReq[c++] = 0x05;
            connectReq[c++] = 0x01;
            connectReq[c++] = 0x00;
            connectReq[c++] = 0x03;
            connectReq[c++] = (byte)hostBytes.Length;
            Array.Copy(hostBytes, 0, connectReq, c, hostBytes.Length);
            c += hostBytes.Length;
            connectReq[c++] = (byte)((targetPort >> 8) & 0xFF);
            connectReq[c++] = (byte)(targetPort & 0xFF);
            ns.Write(connectReq, 0, connectReq.Length);

            byte[] head = new byte[4];
            if (!ReadExact(ns, head, 4, sw, timeoutMs))
            {
                return Fail(sw, "tunnel", "CONNECT 响应超时");
            }
            if (head[1] != 0x00)
            {
                return Fail(sw, "tunnel", "SOCKS5 CONNECT 失败 (REP=" + head[1] + ")");
            }

            // Drain the bound address so the tunnel is fully negotiated
            int addrLen;
            if (head[3] == 0x01)
            {
                addrLen = 4;
            }
            else if (head[3] == 0x04)
            {
                addrLen = 16;
            }
            else if (head[3] == 0x03)
            {
                byte[] lb = new byte[1];
                if (!ReadExact(ns, lb, 1, sw, timeoutMs))
                {
                    return Fail(sw, "tunnel", "CONNECT 响应不完整");
                }
                addrLen = lb[0];
            }
            else
            {
                addrLen = 0;
            }
            byte[] tail = new byte[addrLen + 2];
            if (tail.Length > 0 && !ReadExact(ns, tail, tail.Length, sw, timeoutMs))
            {
                return Fail(sw, "tunnel", "CONNECT 响应不完整");
            }

            ProxyProbeResult ok = new ProxyProbeResult();
            ok.Ok = true;
            ok.Stage = "tunnel";
            ok.LatencyMs = (int)sw.ElapsedMilliseconds;
            ok.Message = "SOCKS5 隧道已建立 → " + targetHost + ":" + targetPort;
            return ok;
        }

        private static ProxyProbeResult HttpConnect(
            NetworkStream ns,
            string proxyHost,
            int proxyPort,
            string username,
            string password,
            string targetHost,
            int targetPort,
            Stopwatch sw,
            int timeoutMs)
        {
            string hostPort = targetHost + ":" + targetPort;
            StringBuilder req = new StringBuilder();
            req.Append("CONNECT ").Append(hostPort).Append(" HTTP/1.1\r\n");
            req.Append("Host: ").Append(hostPort).Append("\r\n");
            if (!string.IsNullOrEmpty(username) || !string.IsNullOrEmpty(password))
            {
                string token = Convert.ToBase64String(Encoding.UTF8.GetBytes(
                    (username != null ? username : string.Empty) + ":" + (password != null ? password : string.Empty)));
                req.Append("Proxy-Authorization: Basic ").Append(token).Append("\r\n");
            }
            req.Append("\r\n");
            byte[] bytes = Encoding.ASCII.GetBytes(req.ToString());
            ns.Write(bytes, 0, bytes.Length);

            StringBuilder head = new StringBuilder();
            byte[] one = new byte[1];
            while (head.Length < 8192)
            {
                if (!ReadExact(ns, one, 1, sw, timeoutMs))
                {
                    return Fail(sw, "handshake", "HTTP CONNECT 响应超时");
                }
                head.Append((char)one[0]);
                int len = head.Length;
                if (len >= 4 &&
                    head[len - 1] == '\n' && head[len - 2] == '\r' &&
                    head[len - 3] == '\n' && head[len - 4] == '\r')
                {
                    break;
                }
            }

            string text = head.ToString();
            Match m = Regex.Match(text, "^HTTP/\\d\\.\\d\\s+(\\d{3})");
            if (!m.Success)
            {
                return Fail(sw, "handshake", "目标端口不是 HTTP 代理");
            }
            int code = 0;
            int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out code);
            if (code == 407)
            {
                return Fail(sw, "auth", "HTTP 代理要求认证（407），请检查账号密码");
            }
            if (code != 200)
            {
                return Fail(sw, "tunnel", "HTTP CONNECT 失败 (状态码 " + code + ")");
            }

            ProxyProbeResult ok = new ProxyProbeResult();
            ok.Ok = true;
            ok.Stage = "tunnel";
            ok.LatencyMs = (int)sw.ElapsedMilliseconds;
            ok.Message = "HTTP 隧道已建立 → " + hostPort;
            return ok;
        }

        private static bool ReadExact(NetworkStream ns, byte[] buffer, int count, Stopwatch sw, int timeoutMs)
        {
            int read = 0;
            while (read < count)
            {
                int remaining = RemainingMs(sw, timeoutMs);
                if (remaining <= 0)
                {
                    return false;
                }
                ns.ReadTimeout = remaining;
                int n;
                try
                {
                    n = ns.Read(buffer, read, count - read);
                }
                catch
                {
                    return false;
                }
                if (n <= 0)
                {
                    return false;
                }
                read += n;
            }
            return true;
        }

        private static int RemainingMs(Stopwatch sw, int timeoutMs)
        {
            long remaining = timeoutMs - sw.ElapsedMilliseconds;
            if (remaining < 1)
            {
                return 1;
            }
            if (remaining > int.MaxValue)
            {
                return int.MaxValue;
            }
            return (int)remaining;
        }

        private static ProxyProbeResult Fail(Stopwatch sw, string stage, string message)
        {
            ProxyProbeResult r = new ProxyProbeResult();
            r.Ok = false;
            r.Stage = stage;
            r.LatencyMs = (int)sw.ElapsedMilliseconds;
            r.Message = message;
            return r;
        }

        private static string DescribeSocketError(Exception ex)
        {
            SocketException se = ex as SocketException;
            if (se != null)
            {
                if (se.SocketErrorCode == SocketError.ConnectionRefused)
                {
                    return "连接被拒绝（端口未监听）";
                }
                if (se.SocketErrorCode == SocketError.TimedOut)
                {
                    return "连接超时";
                }
                if (se.SocketErrorCode == SocketError.HostNotFound)
                {
                    return "无法解析主机名";
                }
                return se.SocketErrorCode.ToString();
            }
            return ex.Message;
        }
    }

    // =====================================================================================
    //  Local proxy scan (current form / Windows system proxy / env / common ports)
    // =====================================================================================
    internal sealed class ProxyScanCandidate
    {
        public string Host;
        public int Port;
        public string Type;
        public List<string> Sources = new List<string>();
        public int LatencyMs;
        public string Message;
    }

    internal sealed class ProxyScanInput
    {
        public string CurrentHost;
        public int CurrentPort;
        public string CurrentType;
        public string CurrentUsername;
        public string CurrentPassword;
    }

    internal static class ProxyScanner
    {
        public static readonly int[] CommonPorts = new int[] { 7890, 7897, 7891, 10808, 10809, 1080, 8118 };
        private static readonly string[] EnvKeys = new string[]
        {
            "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy"
        };

        private static int SourceRank(string source)
        {
            if (source == "current") return 0;
            if (source == "system") return 2;
            if (source == "env") return 3;
            if (source == "port") return 4;
            return 5;
        }

        public static List<ProxyScanCandidate> Scan(ProxyScanInput input, int tcpTimeoutMs, int probeTimeoutMs)
        {
            if (tcpTimeoutMs <= 0)
            {
                tcpTimeoutMs = 800;
            }
            if (probeTimeoutMs <= 0)
            {
                probeTimeoutMs = 4000;
            }

            Dictionary<string, ScanEndpoint> endpoints = new Dictionary<string, ScanEndpoint>(StringComparer.OrdinalIgnoreCase);
            if (input != null && input.CurrentPort > 0)
            {
                AddEndpoint(endpoints, input.CurrentHost, input.CurrentPort, "current");
            }
            string systemProxy = ReadWindowsSystemProxy();
            if (!string.IsNullOrEmpty(systemProxy))
            {
                List<string[]> parsed = ParseWindowsProxyServer(systemProxy);
                for (int i = 0; i < parsed.Count; i++)
                {
                    int p;
                    if (int.TryParse(parsed[i][1], NumberStyles.Integer, CultureInfo.InvariantCulture, out p))
                    {
                        AddEndpoint(endpoints, parsed[i][0], p, "system");
                    }
                }
            }
            for (int k = 0; k < EnvKeys.Length; k++)
            {
                string value = Environment.GetEnvironmentVariable(EnvKeys[k]);
                string host;
                int port;
                if (ParseProxyUrl(value, out host, out port))
                {
                    AddEndpoint(endpoints, host, port, "env");
                }
            }
            for (int i = 0; i < CommonPorts.Length; i++)
            {
                AddEndpoint(endpoints, "127.0.0.1", CommonPorts[i], "port");
            }

            List<ProxyScanCandidate> results = new List<ProxyScanCandidate>();
            foreach (KeyValuePair<string, ScanEndpoint> kv in endpoints)
            {
                ScanEndpoint ep = kv.Value;
                if (!ProxyProber.TcpCheck(ep.Host, ep.Port, tcpTimeoutMs))
                {
                    continue;
                }

                bool hasCreds = ep.Sources.Contains("current");
                string user = hasCreds && input != null ? input.CurrentUsername : null;
                string pass = hasCreds && input != null ? input.CurrentPassword : null;

                ProxyProbeResult[] probes = new ProxyProbeResult[2];
                Thread t1 = new Thread(delegate()
                {
                    probes[0] = ProxyProber.Probe(ep.Host, ep.Port, "socks5", user, pass, probeTimeoutMs);
                });
                Thread t2 = new Thread(delegate()
                {
                    probes[1] = ProxyProber.Probe(ep.Host, ep.Port, "http", user, pass, probeTimeoutMs);
                });
                t1.IsBackground = true;
                t2.IsBackground = true;
                t1.Start();
                t2.Start();
                t1.Join(probeTimeoutMs + 1500);
                t2.Join(probeTimeoutMs + 1500);

                ProxyProbeResult s5 = probes[0];
                ProxyProbeResult http = probes[1];
                ProxyProbeResult chosen = null;
                string type = null;
                if (s5 != null && s5.Ok)
                {
                    chosen = s5;
                    type = "socks5";
                }
                else if (http != null && http.Ok)
                {
                    chosen = http;
                    type = "http";
                }
                if (chosen == null)
                {
                    continue;
                }

                ProxyScanCandidate c = new ProxyScanCandidate();
                c.Host = ep.Host;
                c.Port = ep.Port;
                c.Type = type;
                c.LatencyMs = chosen.LatencyMs;
                c.Message = chosen.Message;
                c.Sources.AddRange(ep.Sources);
                c.Sources.Sort(delegate(string a, string b) { return SourceRank(a).CompareTo(SourceRank(b)); });
                results.Add(c);
            }

            results.Sort(delegate(ProxyScanCandidate a, ProxyScanCandidate b)
            {
                int ra = a.Sources.Count > 0 ? SourceRank(a.Sources[0]) : 9;
                int rb = b.Sources.Count > 0 ? SourceRank(b.Sources[0]) : 9;
                if (ra != rb)
                {
                    return ra.CompareTo(rb);
                }
                return a.LatencyMs.CompareTo(b.LatencyMs);
            });
            return results;
        }

        private sealed class ScanEndpoint
        {
            public string Host;
            public int Port;
            public List<string> Sources = new List<string>();
        }

        private static void AddEndpoint(Dictionary<string, ScanEndpoint> map, string host, int port, string source)
        {
            if (string.IsNullOrWhiteSpace(host) || port <= 0 || port > 65535)
            {
                return;
            }
            string key = host.Trim().ToLowerInvariant() + ":" + port.ToString(CultureInfo.InvariantCulture);
            ScanEndpoint ep;
            if (!map.TryGetValue(key, out ep))
            {
                ep = new ScanEndpoint();
                ep.Host = host.Trim();
                ep.Port = port;
                map[key] = ep;
            }
            if (!ep.Sources.Contains(source))
            {
                ep.Sources.Add(source);
            }
        }

        public static bool ParseProxyUrl(string value, out string host, out int port)
        {
            host = null;
            port = 0;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }
            Match m = Regex.Match(value.Trim(),
                "^(?:([a-z0-9]+)://)?(?:[^@/]*@)?(\\[[^\\]]+\\]|[^:/]+):(\\d{1,5})(?:/.*)?$",
                RegexOptions.IgnoreCase);
            if (!m.Success)
            {
                return false;
            }
            int p;
            if (!int.TryParse(m.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out p) || p < 1 || p > 65535)
            {
                return false;
            }
            string h = m.Groups[2].Value.Trim();
            if (h.StartsWith("[") && h.EndsWith("]"))
            {
                h = h.Substring(1, h.Length - 2);
            }
            if (h.Length == 0)
            {
                return false;
            }
            host = h;
            port = p;
            return true;
        }

        public static List<string[]> ParseWindowsProxyServer(string value)
        {
            List<string[]> list = new List<string[]>();
            if (string.IsNullOrWhiteSpace(value))
            {
                return list;
            }
            string[] parts = value.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.Length == 0)
                {
                    continue;
                }
                int eq = part.IndexOf('=');
                string endpoint = eq >= 0 ? part.Substring(eq + 1) : part;
                string host;
                int port;
                if (ParseProxyUrl(endpoint, out host, out port))
                {
                    list.Add(new string[] { host, port.ToString(CultureInfo.InvariantCulture) });
                }
            }
            return list;
        }

        public static string ReadWindowsSystemProxy()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    "Software\\Microsoft\\Windows\\CurrentVersion\\Internet Settings", false))
                {
                    if (key == null)
                    {
                        return null;
                    }
                    object enable = key.GetValue("ProxyEnable");
                    if (enable == null)
                    {
                        return null;
                    }
                    int enabled = 0;
                    try
                    {
                        enabled = Convert.ToInt32(enable, CultureInfo.InvariantCulture);
                    }
                    catch
                    {
                        enabled = 0;
                    }
                    if (enabled != 1)
                    {
                        return null;
                    }
                    object server = key.GetValue("ProxyServer");
                    string s = server as string;
                    return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
                }
            }
            catch
            {
                return null;
            }
        }
    }

    // =====================================================================================
    //  Background patch guard (~10s poll + new Antigravity.exe main process)
    // =====================================================================================
    internal sealed class AntigravityPatchNotice
    {
        public string Kind;
        public string Message;
        public string ClientDir;
        public bool PromptRestart;
        public string Reason;
        public int Pid;
    }

    internal sealed class AntigravityPatchGuard : IDisposable
    {
        private readonly AntigravityProxyManager _manager = new AntigravityProxyManager();
        private readonly object _lock = new object();
        private readonly HashSet<int> _seenPids = new HashSet<int>();
        private readonly HashSet<int> _promptedPids = new HashSet<int>();
        private readonly HashSet<int> _verifiedLoadedPids = new HashSet<int>();
        private System.Threading.Timer _timer;
        private bool _disposed;
        private int _tickBusy;
        private long _lastRestorePromptTicks;
        private long _lastFailurePromptTicks;
        private string _lastSnapshotCfgPath;
        private long _lastSnapshotCfgTicks;
        private long _lastSnapshotCfgLen = -1;
        private static readonly long RestorePromptCooldownTicks = TimeSpan.FromMinutes(5).Ticks;
        private static readonly long FailurePromptCooldownTicks = TimeSpan.FromMinutes(10).Ticks;

        public volatile bool Enabled;
        public string ClientDirOverride;

        public event Action<AntigravityPatchNotice> Notice;

        public void Start()
        {
            lock (_lock)
            {
                if (_disposed || _timer != null)
                {
                    return;
                }
                _timer = new System.Threading.Timer(OnTimer, null, 4000, 15000);
            }
        }

        public void RunCheckNow()
        {
            ThreadPool.QueueUserWorkItem(delegate(object state) { SafeTick(); });
        }

        private void OnTimer(object state)
        {
            SafeTick();
        }

        private void SafeTick()
        {
            if (_disposed || !Enabled)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref _tickBusy, 1, 0) != 0)
            {
                return;
            }
            try
            {
                RunCheckCore();
            }
            catch (Exception ex)
            {
                AppLogger.Warn("AGP", "后台补丁守护检查异常: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _tickBusy, 0);
            }
        }

        private void RunCheckCore()
        {
            string dir = _manager.ResolveClientDir(ClientDirOverride);
            if (string.IsNullOrEmpty(dir))
            {
                return;
            }

            List<int> pids = _manager.FindClientPids(dir);
            bool newProcess = false;
            HashSet<int> verifiedCopy;
            lock (_lock)
            {
                for (int i = 0; i < pids.Count; i++)
                {
                    if (_seenPids.Add(pids[i]))
                    {
                        newProcess = true;
                    }
                }
                PruneExitedPidsLocked(_seenPids, pids);
                PruneExitedPidsLocked(_promptedPids, pids);
                PruneExitedPidsLocked(_verifiedLoadedPids, pids);
                verifiedCopy = new HashSet<int>(_verifiedLoadedPids);
            }

            AntigravityPatchStatus st = _manager.GetStatus(dir, pids, verifiedCopy);
            if (st.RunningPid > 0 && st.DllLoaded == true)
            {
                lock (_lock)
                {
                    if (_seenPids.Contains(st.RunningPid))
                    {
                        _verifiedLoadedPids.Add(st.RunningPid);
                    }
                }
            }
            if (st.NeedsPatch)
            {
                AppLogger.Warn("AGP", "检测到客户端补丁缺失 (" + dir + ")，开始自动恢复");
                AntigravityDeployResult r = _manager.DeployOrRepair(dir);
                if (!r.Ok)
                {
                    AppLogger.Error("AGP", "补丁自动恢复失败: " + r.Reason + (string.IsNullOrEmpty(r.Error) ? string.Empty : " (" + r.Error + ")"));
                    RaiseFailure(dir, r.Reason, r.Error);
                    return;
                }
                AppLogger.Info("AGP", "补丁已自动恢复: " + string.Join(", ", r.Restored.ToArray()));
                RaiseRestored(dir, r.Restored, newProcess ? pids.Count > 0 : false);
                return;
            }

            if (!st.ConfigValid)
            {
                AppLogger.Warn("AGP", "config.json 无法解析，跳过补丁守护: " + (st.ConfigError != null ? st.ConfigError : "未知原因"));
                return;
            }

            // Patch healthy: refresh snapshot only when config file metadata changes (or snapshot missing).
            try
            {
                long cfgTicks;
                long cfgLen;
                if (AntigravityProxyManager.TryGetFileStamp(st.ConfigPath, out cfgTicks, out cfgLen))
                {
                    string snapshotPath = AntigravityPaths.PatchGuardSnapshotPath;
                    bool needCheck = !string.Equals(_lastSnapshotCfgPath, st.ConfigPath, StringComparison.OrdinalIgnoreCase) ||
                                     _lastSnapshotCfgTicks != cfgTicks ||
                                     _lastSnapshotCfgLen != cfgLen ||
                                     !File.Exists(snapshotPath);
                    if (needCheck)
                    {
                        string cfgText = File.ReadAllText(st.ConfigPath, Encoding.UTF8);
                        bool changed = true;
                        try
                        {
                            if (File.Exists(snapshotPath))
                            {
                                changed = !string.Equals(File.ReadAllText(snapshotPath, Encoding.UTF8), cfgText, StringComparison.Ordinal);
                            }
                        }
                        catch
                        {
                            changed = true;
                        }
                        if (changed)
                        {
                            AntigravityConfigStore store = new AntigravityConfigStore(dir);
                            store.SavePatchGuardSnapshot(cfgText);
                            AppLogger.Info("AGP", "已更新 config.json 快照");
                        }
                        _lastSnapshotCfgPath = st.ConfigPath;
                        _lastSnapshotCfgTicks = cfgTicks;
                        _lastSnapshotCfgLen = cfgLen;
                    }
                }
            }
            catch
            {
            }

            if (st.RunningPid > 0 && st.DllLoaded.HasValue && !st.DllLoaded.Value)
            {
                bool prompt = false;
                lock (_lock)
                {
                    prompt = _promptedPids.Add(st.RunningPid);
                }
                if (prompt)
                {
                    AppLogger.Warn("AGP", "补丁文件齐全，但客户端 (PID " + st.RunningPid + ") 未加载 DLL");
                    AntigravityPatchNotice notice = new AntigravityPatchNotice();
                    notice.Kind = "notLoaded";
                    notice.ClientDir = dir;
                    notice.Pid = st.RunningPid;
                    notice.PromptRestart = true;
                    notice.Message = "代理补丁文件已就位，但当前客户端没有加载它（通常是刚更新或刚恢复）。\n\n是否立即重启客户端使其生效？\n选「否」可稍后手动重启。";
                    Raise(notice);
                }
            }
        }

        private static void PruneExitedPidsLocked(HashSet<int> set, List<int> activePids)
        {
            if (set.Count == 0)
            {
                return;
            }
            List<int> stale = null;
            foreach (int pid in set)
            {
                if (!activePids.Contains(pid))
                {
                    if (stale == null)
                    {
                        stale = new List<int>();
                    }
                    stale.Add(pid);
                }
            }
            if (stale != null)
            {
                for (int i = 0; i < stale.Count; i++)
                {
                    set.Remove(stale[i]);
                }
            }
        }

        private void RaiseRestored(string dir, List<string> files, bool immediate)
        {
            long now = DateTime.UtcNow.Ticks;
            if (!immediate && now - Interlocked.Read(ref _lastRestorePromptTicks) < RestorePromptCooldownTicks)
            {
                return;
            }
            Interlocked.Exchange(ref _lastRestorePromptTicks, now);
            AntigravityPatchNotice notice = new AntigravityPatchNotice();
            notice.Kind = "restored";
            notice.ClientDir = dir;
            notice.PromptRestart = true;
            notice.Message = "客户端更新清除了代理补丁，已自动恢复（" + string.Join(", ", files.ToArray()) + "）。\n\n需要重启客户端才能生效。是否立即重启？\n选「否」可稍后手动重启。";
            Raise(notice);
        }

        private void RaiseFailure(string dir, string reason, string error)
        {
            long now = DateTime.UtcNow.Ticks;
            if (now - Interlocked.Read(ref _lastFailurePromptTicks) < FailurePromptCooldownTicks)
            {
                return;
            }
            Interlocked.Exchange(ref _lastFailurePromptTicks, now);
            AntigravityPatchNotice notice = new AntigravityPatchNotice();
            notice.Kind = "failed";
            notice.ClientDir = dir;
            notice.PromptRestart = false;
            notice.Reason = reason;
            string reasonText = DescribeDeployReason(reason);
            notice.Message = "代理补丁恢复失败：" + reasonText +
                (string.IsNullOrEmpty(error) ? string.Empty : "（" + error + "）") +
                "\n\n客户端目录：" + dir +
                "\n请先完全退出客户端，再在控制面板点击「一键修复/部署」重试。";
            Raise(notice);
        }

        private static string DescribeDeployReason(string reason)
        {
            if (reason == "noDllSource")
            {
                return "内置的 version.dll 不可用";
            }
            if (reason == "noConfigSource")
            {
                return "没有可用的 config.json（快照与默认配置都写不出来）";
            }
            if (reason == "archMismatch")
            {
                return "version.dll 与客户端主程序架构不一致";
            }
            if (reason == "io")
            {
                return "写入客户端目录失败（可能权限不足或文件被占用）";
            }
            return reason != null ? reason : "未知原因";
        }

        private void Raise(AntigravityPatchNotice notice)
        {
            Action<AntigravityPatchNotice> handler = Notice;
            if (handler != null)
            {
                try
                {
                    handler(notice);
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _disposed = true;
                if (_timer != null)
                {
                    _timer.Dispose();
                    _timer = null;
                }
            }
        }
    }
}
