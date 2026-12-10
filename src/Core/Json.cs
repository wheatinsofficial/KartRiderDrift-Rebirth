using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace Rebirth
{
    /// <summary>JSON 小工具：一律用 Dictionary&lt;string,object&gt; / List&lt;object&gt;，数字统一成 long。</summary>
    static class J
    {
        static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = 256 * 1024 * 1024, RecursionLimit = 256 };
        }

        public static object Read(string text) { return Normalize(Serializer().DeserializeObject(text)); }

        static object Normalize(object value)
        {
            var map = value as Dictionary<string, object>;
            if (map != null) return map.ToDictionary(p => p.Key, p => Normalize(p.Value));
            var array = value as object[];
            if (array != null) return array.Select(Normalize).ToList();
            return value;
        }

        public static string Write(object value) { return Serializer().Serialize(value); }
        public static object Copy(object value) { return Read(Write(value)); }

        public static Dictionary<string, object> D(object value)
        {
            var d = value as Dictionary<string, object>;
            if (d == null) throw new ArgumentException("期望对象");
            return d;
        }

        public static List<object> A(object value)
        {
            var a = value as List<object>;
            if (a == null) throw new ArgumentException("期望数组");
            return a;
        }

        public static Dictionary<string, object> M(params object[] pairs)
        {
            var result = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2) result[(string)pairs[i]] = pairs[i + 1];
            return result;
        }

        public static List<object> L(params object[] values) { return values.ToList(); }

        public static object Get(Dictionary<string, object> d, string key, object fallback = null)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : fallback;
        }

        public static Dictionary<string, object> Map(Dictionary<string, object> d, string key) { return D(d[key]); }
        public static List<object> List(Dictionary<string, object> d, string key) { return A(d[key]); }

        public static Dictionary<string, object> EnsureMap(Dictionary<string, object> d, string key)
        {
            if (!d.ContainsKey(key) || !(d[key] is Dictionary<string, object>)) d[key] = M();
            return D(d[key]);
        }

        public static List<object> EnsureList(Dictionary<string, object> d, string key)
        {
            if (!d.ContainsKey(key) || !(d[key] is List<object>)) d[key] = L();
            return A(d[key]);
        }

        public static string S(object value)
        {
            if (value == null) return "";
            if (!(value is string)) throw new ArgumentException("期望字符串");
            return (string)value;
        }

        public static bool IsInt(object value) { return value is int || value is long; }

        public static long I(object value)
        {
            if (value == null) return 0;
            if (!IsInt(value))
            {
                long parsed;
                if (value is string && long.TryParse((string)value, out parsed)) return parsed;
                throw new ArgumentException("期望整数");
            }
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        public static double N(object value) { return value == null ? 0 : Convert.ToDouble(value, CultureInfo.InvariantCulture); }

        public static bool B(object value)
        {
            if (value is bool) return (bool)value;
            if (value is long) return (long)value != 0;
            if (value is string) return ((string)value).Length != 0;
            throw new ArgumentException("期望布尔");
        }

        public static bool Truth(object value)
        {
            if (value == null) return false;
            if (value is string) return ((string)value).Length != 0;
            if (value is bool) return (bool)value;
            var collection = value as ICollection;
            if (collection != null) return collection.Count != 0;
            return N(value) != 0;
        }

        public static bool Same(object a, object b)
        {
            var x = a as Dictionary<string, object>;
            var y = b as Dictionary<string, object>;
            if (x != null && y != null) return x.Count == y.Count && x.All(p => y.ContainsKey(p.Key) && Same(p.Value, y[p.Key]));
            var l = a as List<object>;
            var r = b as List<object>;
            if (l != null && r != null) return l.Count == r.Count && !l.Where((v, i) => !Same(v, r[i])).Any();
            if (a == null || b == null) return a == b;
            if (IsInt(a) && IsInt(b)) return I(a) == I(b);
            return a.Equals(b);
        }

        public static void Put(Dictionary<string, object> target, Dictionary<string, object> values)
        {
            foreach (var p in values) target[p.Key] = p.Value;
        }

        public static string Now() { return DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture); }
        public static long Millis() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }

        public static void Need(bool valid, string message) { if (!valid) throw new ArgumentException(message); }

        public static bool NumericId(object value)
        {
            var text = value as string;
            return text != null && text.Length > 0 && text.All(c => c >= '0' && c <= '9');
        }

        /// <summary>从字符串里取第一个 <c>"key":</c> 后的字符串值（不走完整 JSON 解析，用于宽松探测）。</summary>
        public static string ProbeString(string text, string key)
        {
            if (text == null) return null;
            string needle = "\"" + key + "\":";
            int at = text.IndexOf(needle, StringComparison.Ordinal);
            if (at < 0) return null;
            int i = at + needle.Length;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length || text[i] != '"') return null;
            i++;
            var sb = new StringBuilder();
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '\\' && i + 1 < text.Length) { sb.Append(text[i + 1]); i += 2; continue; }
                if (c == '"') break;
                sb.Append(c); i++;
            }
            return sb.ToString();
        }
    }

    /// <summary>线路加解密：客户端 WS 负载是 Base64(IV + AES-256-CBC(UTF8 JSON))。</summary>
    static class Codec
    {
        static readonly byte[] WireKey = Hex("b0acd584d3b3c28447768cbbff48f6f3bcd92c3b8aa44f81b36e81e03cfef22a");

        public static byte[] Hex(string text)
        {
            var bytes = new byte[text.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(text.Substring(i * 2, 2), 16);
            return bytes;
        }

        public static byte[] Crypt(byte[] data, byte[] key, byte[] iv, bool encrypt)
        {
            using (var aes = Aes.Create())
            {
                aes.Key = key; aes.IV = iv; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
                using (var xform = encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor())
                    return xform.TransformFinalBlock(data, 0, data.Length);
            }
        }

        public static string Encode(string text)
        {
            byte[] iv = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(iv);
            return Convert.ToBase64String(iv.Concat(Crypt(Encoding.UTF8.GetBytes(text), WireKey, iv, true)).ToArray());
        }

        public static string Decode(string text)
        {
            byte[] raw = Convert.FromBase64String(text);
            J.Need(raw.Length > 16, "帧太短");
            return Encoding.UTF8.GetString(Crypt(raw.Skip(16).ToArray(), WireKey, raw.Take(16).ToArray(), false));
        }
    }

    /// <summary>内嵌资源（assets/LocalData.zip）：模板与车辆数据。</summary>
    static class Bundle
    {
        static readonly Dictionary<string, string> Files = Load();

        static Dictionary<string, string> Load()
        {
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var stream = typeof(Bundle).Assembly.GetManifestResourceStream("LocalData.zip"))
            {
                if (stream == null) throw new InvalidOperationException("内嵌数据 LocalData.zip 缺失");
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                    foreach (var entry in zip.Entries)
                        if (entry.Length > 0)
                            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
                                files[entry.FullName.Replace('\\', '/')] = reader.ReadToEnd();
            }
            return files;
        }

        public static bool Has(string name) { return Files.ContainsKey(name); }
        public static string Text(string name) { return Files[name]; }
        public static Dictionary<string, object> Data(string name) { return J.D(J.Read(Text("data/" + name + ".json"))); }
        public static Dictionary<string, object> Templates() { return J.D(J.Read(Text("responses.json"))); }
    }
}
