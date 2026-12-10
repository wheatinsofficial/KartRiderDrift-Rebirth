using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Rebirth
{
    /// <summary>
    /// 单场比赛的车速车身参数包（PcKartBodyParamUpdated）。
    ///
    /// 为什么必须有这一个主动推送：
    /// 客户端点“练习场/计时赛”后，会先发 PqTimeAttackPrepare，随后再要一次
    /// ChannelParam_KartChannelParam。它在这两步之后**不是**等服务端的应答，
    /// 而是等服务端主动推一帧车速车身包。收不到就一直停在加载界面（进度条不动、
    /// 网络空闲、主线程空转），这正是我们之前一直卡住的位置。
    ///
    /// 线格式（Steam 版固定 205 字节，字段顺序与客户端原生结构一致）：
    ///   float32 × 46 + int32 × 4 + bool × 5 = 184 + 16 + 5 = 205
    ///   draftTick 在概念上是整数，但 Steam 线上结构按 float32 写入（参考宿主 IL 已核对）。
    /// 明文按 AES-256-CBC / PKCS7 加密后 Base64，放进 speedBodyParamStr。
    ///   key = SHA256("LocalQA" + sharedValue + "_key")
    ///   iv  = SHA256("LocalQA" + sharedValue + "_iv") 的前 16 字节
    /// sharedValue 来自登录应答（本工程模板里是 RebirthBodyV1），客户端用它解包。
    ///
    /// 语义：这张表是**叠加在频道基线（ChannelParam）之上的增量**，
    /// 所以连续物理量一律给 0＝不改动基线；只有槽位、计时、倍率这类
    /// 结构性字段需要给游戏本身的默认常量。
    /// </summary>
    static class RaceBody
    {
        /// <summary>205 字节明文里的字段顺序，必须与客户端原生结构逐字一致。</summary>
        static readonly string[] Order =
        {
            "Mass", "forwardAccelForce", "driftEscapeForce", "backwardAccelForce", "gripBrake",
            "slipBrake", "useTransformBooster", "transAccelFactor", "boostAccelFactor", "normalBoosterTime",
            "teamBoosterTime", "animalBoosterTime", "startBoosterTime", "startBoosterTimeItem", "startBoosterTimeSpeed",
            "startForwardAccelFactor", "startForwardAccelFactorItem", "startForwardAccelFactorSpeed", "maxSteerDeg", "steerConstraint",
            "frontGripFactor", "rearGripFactor", "driftTrigFactor", "driftTrigTime", "driftSlipFactor",
            "cornerDrawFactor", "driftLeanFactor", "steerLeanFactor", "forceSlipEscapeFactor", "driftMaxGauge",
            "driftGaugePreservePercent", "airFriction", "dragFactor", "antiCollideBalance", "draftMulAccelFactor",
            "draftTick", "driftBoostMulAccelFactor", "driftBoostTick", "chargeBoostBySpeed", "bUseExtendedAfterBooster",
            "boostAccelFactorOnlyItem", "evadeForce", "bMotorCycleType", "bAutoLongSlideDrift", "speedSlotCapacity",
            "itemSlotCapacity", "specialSlotCapacity", "autoChargeLowSpeed", "bTransformAutoCharge", "descEngineGrade",
            "descBalance", "descStability", "descEnchantCap", "descCornering", "TransformTime"
        };

        internal static bool IsFlag(string field) { return Flags.Contains(field); }

        internal static bool IsCounter(string field) { return Counters.Contains(field); }

        /// <summary>写成 1 字节布尔而不是 float 的字段。</summary>
        static readonly HashSet<string> Flags = new HashSet<string>(StringComparer.Ordinal)
        {
            "useTransformBooster", "bUseExtendedAfterBooster", "bMotorCycleType",
            "bAutoLongSlideDrift", "bTransformAutoCharge"
        };

        /// <summary>写成 int32 而不是 float 的字段。</summary>
        static readonly HashSet<string> Counters = new HashSet<string>(StringComparer.Ordinal)
        {
            "driftBoostTick", "speedSlotCapacity", "itemSlotCapacity", "specialSlotCapacity"
        };

        /// <summary>
        /// 结构性默认值。连续物理量不在表里＝按 0 写，表示沿用频道基线。
        /// 这些是游戏本体的结构常量（槽位 2/2/1、起跑加速 1 秒、倍率 1 等），
        /// 与具体车型无关。
        /// </summary>
        static readonly Dictionary<string, object> Structure = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            { "useTransformBooster", false },
            { "animalBoosterTime", 2000f },
            { "startBoosterTime", 1000f },
            { "startBoosterTimeItem", 1000f },
            { "startBoosterTimeSpeed", 1000f },
            { "startForwardAccelFactor", 1f },
            { "startForwardAccelFactorItem", 1f },
            { "startForwardAccelFactorSpeed", 1f },
            { "forceSlipEscapeFactor", 1.1f },
            { "antiCollideBalance", 1f },
            { "draftMulAccelFactor", 1f },
            { "driftBoostMulAccelFactor", 1f },
            { "driftBoostTick", 500 },
            { "bUseExtendedAfterBooster", false },
            { "boostAccelFactorOnlyItem", 1.5f },
            { "evadeForce", 11f },
            { "bMotorCycleType", false },
            { "bAutoLongSlideDrift", false },
            { "speedSlotCapacity", 2 },
            { "itemSlotCapacity", 2 },
            { "specialSlotCapacity", 1 },
            { "autoChargeLowSpeed", 999999f },
            { "bTransformAutoCharge", true }
        };

        /// <summary>
        /// 客户端会在这几类请求之后等车速包；PqGetPublicDynData 只认频道参数那一条。
        /// 应答码非 0（被拒绝）时不推，否则客户端会拿一帧无效车身继续往下走。
        /// </summary>
        public static bool Needed(string type, Dictionary<string, object> request, Dictionary<string, object> reply)
        {
            object result = J.Get(reply, "result", null);
            if (result == null) return false;
            if (J.I(J.Get(J.D(result), "code", 0)) != 0) return false;
            switch (type)
            {
                case "PqKartGearReset":
                case "PqLoginComplete":
                case "PqKartGearSet":
                case "PqKartUpgrade":
                case "PqItemPresetOnUpdate":
                case "PqItemPresetLoad":
                case "PqTimeAttackPrepare":
                case "PqTimeAttackStart":
                case "PqApplySpeedBodyParamForSingleRace":
                    return true;
                case "PqGetPublicDynData":
                    return J.S(J.Get(request, "name", "")).IndexOf("ChannelParam_KartChannelParam", StringComparison.Ordinal) >= 0;
                default:
                    return false;
            }
        }

        /// <summary>构造要主动发出的那一帧。sharedValue 为空时退回空车速串（等价于“清掉账号车身”）。</summary>
        public static Dictionary<string, object> Packet(string shared)
        {
            return Packet(shared, null, null);
        }

        /// <summary>
        /// 带车型的那一帧：先用该车自己的真实物理参数（采样所得），
        /// 再把「当前齿轮档位 - 采样档位」的增量叠上去。
        /// 车型查不到时退回全零增量（＝沿用频道基线，能进图但手感与改装无差别）。
        /// </summary>
        public static Dictionary<string, object> Packet(string shared, string kartId, Dictionary<string, object> gears)
        {
            Dictionary<string, object> fields = KartBodies.Build(kartId, gears);
            byte[] plain = Pack(fields);
            string speed = String.IsNullOrEmpty(shared) ? "" : Seal(plain, shared);
            Announce(kartId, gears, fields);
            return J.M("_type", "PcKartBodyParamUpdated", "speedBodyParamStr", speed, "itemBodyParamStr", "");
        }

        /// <summary>按字段顺序打包成 205 字节小端结构。extra 为空＝全部沿用结构默认值/零增量。</summary>
        public static byte[] Pack(Dictionary<string, object> extra = null)
        {
            var buffer = new MemoryStream(205);
            using (var writer = new BinaryWriter(buffer, Encoding.UTF8, true))
            {
                foreach (string field in Order)
                {
                    object value;
                    if (extra == null || !extra.TryGetValue(field, out value)) Structure.TryGetValue(field, out value);
                    if (Flags.Contains(field)) writer.Write(value != null && J.Truth(value));
                    else if (Counters.Contains(field)) writer.Write(value == null ? 0 : (int)Math.Round(J.N(value)));
                    else writer.Write(value == null ? 0f : Convert.ToSingle(value, CultureInfo.InvariantCulture));
                }
            }
            byte[] plain = buffer.ToArray();
            if (plain.Length != 205)
                throw new InvalidOperationException("车速车身参数长度应为 205 字节，实际 " + plain.Length + "。");
            return plain;
        }

        /// <summary>日志口子，由网关注入；同一台车同一套齿轮只记一次。</summary>
        public static Action<string> Note;
        static string announced;

        static void Announce(string kartId, Dictionary<string, object> gears, Dictionary<string, object> fields)
        {
            if (Note == null) return;
            string key = kartId + "|" + (gears == null ? "" : J.Write(gears));
            if (key == announced) return;
            announced = key;
            if (fields == null)
            {
                Note("车速包：车型「" + (String.IsNullOrEmpty(kartId) ? "未知" : kartId) + "」没有可用的物理参数，本次按全零增量下发（手感＝频道基线）");
                return;
            }
            Note("车速包：车型 " + kartId + "，漂移逃逸力 " + Value(fields, "driftEscapeForce")
                + "，前进加速 " + Value(fields, "forwardAccelForce")
                + "，变形加速 " + Value(fields, "transAccelFactor")
                + "，漂移集气 " + Value(fields, "driftMaxGauge")
                + "，齿轮 " + (gears == null || gears.Count == 0 ? "无" : J.Write(gears)));
        }

        static string Value(Dictionary<string, object> fields, string name)
        {
            object value;
            if (fields == null || !fields.TryGetValue(name, out value) || value == null) return "-";
            return Convert.ToSingle(value, CultureInfo.InvariantCulture).ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>打包并按 sharedValue 加密，得到 speedBodyParamStr 该填的字符串。</summary>
        public static string Sealed(Dictionary<string, object> fields, string shared)
        {
            if (String.IsNullOrEmpty(shared)) return "";
            return Seal(Pack(fields), shared);
        }

        /// <summary>AES-256-CBC / PKCS7，密钥与 IV 都由 sharedValue 派生。</summary>
        static string Seal(byte[] plain, string shared)
        {
            byte[] key, iv;
            Derive(shared, out key, out iv);
            using (var aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = key;
                aes.IV = iv;
                using (ICryptoTransform encryptor = aes.CreateEncryptor())
                {
                    byte[] cipher = encryptor.TransformFinalBlock(plain, 0, plain.Length);
                    return Convert.ToBase64String(cipher);
                }
            }
        }

        static void Derive(string shared, out byte[] key, out byte[] iv)
        {
            using (var sha = SHA256.Create())
            {
                key = sha.ComputeHash(Encoding.UTF8.GetBytes("LocalQA" + shared + "_key"));
                byte[] full = sha.ComputeHash(Encoding.UTF8.GetBytes("LocalQA" + shared + "_iv"));
                iv = new byte[16];
                Array.Copy(full, iv, 16);
            }
        }

        /// <summary>
        /// 自检：加密再解回来必须逐字节一致，且长度落在客户端期望的 205。
        /// 只在启动时跑一次，任何一侧写错都能立刻发现，而不是等到进图才卡住。
        /// </summary>
        public static string SelfTest(string shared)
        {
            byte[] plain = Pack();
            if (String.IsNullOrEmpty(shared)) return "未配置 sharedValue，车速包将按空串下发（等同清除账号车身）";
            string sealedText = Seal(plain, shared);
            byte[] key, iv;
            Derive(shared, out key, out iv);
            using (var aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = key;
                aes.IV = iv;
                using (ICryptoTransform decryptor = aes.CreateDecryptor())
                {
                    byte[] cipher = Convert.FromBase64String(sealedText);
                    byte[] back = decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
                    if (back.Length != plain.Length) throw new InvalidOperationException("车速包往返长度不一致");
                    for (int i = 0; i < back.Length; i++)
                        if (back[i] != plain[i]) throw new InvalidOperationException("车速包往返第 " + i + " 字节不一致");
                }
            }
            return "车速包自检通过：明文 " + plain.Length + " 字节，密文 Base64 " + sealedText.Length + " 字符";
        }

        /// <summary>诊断用：把明文各字段摊成一行，便于和日志对照。</summary>
        public static string Describe()
        {
            return Describe(null);
        }

        /// <summary>诊断用：把生效后的明文各字段摊成一行（extra 里的值优先）。</summary>
        public static string Describe(Dictionary<string, object> extra)
        {
            var text = new StringBuilder();
            foreach (string field in Order)
            {
                object value;
                if (extra == null || !extra.TryGetValue(field, out value)) Structure.TryGetValue(field, out value);
                if (value == null) value = Flags.Contains(field) ? (object)false : (Counters.Contains(field) ? 0 : 0f);
                if (text.Length > 0) text.Append(' ');
                text.Append(field).Append('=').Append(Convert.ToString(value, CultureInfo.InvariantCulture));
            }
            return text.ToString();
        }
    }

    /// <summary>
    /// Steam 版逐车车身（资产 steam-race-body.json，由 tools/build-steam-bodies.py 生成）。
    ///
    /// 三层数据必须分清，混用就会出现「所有车手感一样」：
    ///   1. baseline / gears：本机「跑跑漂移启动器」实测可用的 Steam 55 字段基准与逐档增量。
    ///      Mass=1000 这类结构性值来自它；之前用 Nexon 采样值（Mass 全 0）会让参数被客户端丢弃。
    ///   2. karts：249 辆竞速车实采「重置性能」相对锚点车的差值，只用来体现车型固有差异。
    ///      不照搬 Nexon 的 66 字段布局（那是 243 字节结构，Steam 只认 205 字节）。
    ///   3. 未覆盖的两辆车沿用锚点差值，仍能按档位改装。
    /// 齿轮档位是「从重置基线加到当前档」的累计增量，直接叠加，不再减采样快照。
    /// </summary>
    static class KartBodies
    {
        static bool loaded;
        static Dictionary<string, object> baseline;
        static Dictionary<string, object> gears;
        static Dictionary<string, object> karts;

        static void Load()
        {
            if (loaded) return;
            loaded = true;
            try
            {
                var root = Bundle.Data("steam-race-body");
                baseline = J.Map(root, "baseline");
                gears = J.Map(root, "gears");
                karts = J.Map(root, "karts");
            }
            catch (Exception error)
            {
                baseline = null;
                gears = null;
                karts = null;
                if (RaceBody.Note != null) RaceBody.Note("Steam 车身表加载失败，车速包退回结构默认值：" + error.Message);
            }
        }

        /// <summary>这台车是否有可用的逐车数据（库存界面用它决定显不显示“无数据”）。</summary>
        public static bool Has(string kartId)
        {
            Load();
            return karts != null && !String.IsNullOrEmpty(kartId) && karts.ContainsKey(kartId);
        }

        public static Dictionary<string, object> Build(string kartId, Dictionary<string, object> gears)
        {
            Load();
            if (baseline == null || karts == null || String.IsNullOrEmpty(kartId)) return null;
            object record;
            if (!karts.TryGetValue(kartId, out record)) return null;
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var pair in baseline) values[pair.Key] = Restore(pair.Key, pair.Value);
            foreach (var pair in J.D(record))
            {
                object current;
                if (!values.TryGetValue(pair.Key, out current)) continue;
                // 逐车差值只含连续物理量；布尔和槽位保持 Steam 基准的结构值。
                if (RaceBody.IsFlag(pair.Key) || RaceBody.IsCounter(pair.Key)) continue;
                values[pair.Key] = Convert.ToSingle(current, CultureInfo.InvariantCulture)
                    + Convert.ToSingle(pair.Value, CultureInfo.InvariantCulture);
            }
            if (gears != null && KartBodies.gears != null)
                foreach (var pair in gears)
                    ApplyGear(values, pair.Key, J.I(pair.Value), KartBodies.gears);
            return values;
        }

        /// <summary>JSON 数字统一是 double，按字段性质还原成布尔 / int / float。</summary>
        static object Restore(string field, object value)
        {
            if (RaceBody.IsFlag(field)) return J.Truth(value) || J.N(value) != 0;
            if (RaceBody.IsCounter(field)) return (int)Math.Round(J.N(value));
            return Convert.ToSingle(value, CultureInfo.InvariantCulture);
        }

        static void ApplyGear(Dictionary<string, object> values, string gear, long level,
            Dictionary<string, object> tables)
        {
            object raw;
            if (!tables.TryGetValue(gear, out raw)) return;
            var levels = J.D(raw);
            if (level < 0) level = 0;
            if (level > 10) level = 10;
            var patch = LevelPatch(levels, level);
            if (patch == null) return;
            foreach (var pair in patch)
            {
                object current;
                if (!values.TryGetValue(pair.Key, out current)) continue;
                if (RaceBody.IsFlag(pair.Key)) values[pair.Key] = J.Truth(pair.Value) || J.N(pair.Value) != 0;
                else if (RaceBody.IsCounter(pair.Key)) values[pair.Key] = (int)Math.Round(J.N(current) + J.N(pair.Value));
                else values[pair.Key] = Convert.ToSingle(current, CultureInfo.InvariantCulture)
                    + Convert.ToSingle(pair.Value, CultureInfo.InvariantCulture);
            }
        }

        static Dictionary<string, object> LevelPatch(Dictionary<string, object> levels, long level)
        {
            if (level <= 0) return null;
            object patch;
            if (!levels.TryGetValue(level.ToString(CultureInfo.InvariantCulture), out patch) || patch == null) return null;
            return J.D(patch);
        }
    }
}
