using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Rebirth
{
    sealed class PerformanceUnavailable : ArgumentException
    {
        public PerformanceUnavailable(string message) : base(message) { }
    }

    /// <summary>
    /// 车身性能参数的分发口：把「这台车 + 这套齿轮」翻译成客户端真正认的那一帧。
    ///
    /// 早期这里自己拼过一份 243 字节的全字段明文（66 个字段紧凑拼接），密钥又用
    /// 「账号名 + sharedValue」派生；对 Steam 客户端是两处都不对：它的车身结构只有
    /// 55 个字段（205 字节），密钥前缀固定是 LocalQA。结果就是登录、进图都正常，
    /// 但车身参数从没被采纳——表现正是「所有车手感一样、装齿轮没反应」。
    /// 现在统一走 RaceBody 的 205 字节打包，物理参数由每车采样表给出。
    /// </summary>
    sealed class Performance
    {
        public const string Shared = "RebirthBodyV1";

        readonly Dictionary<string, object> balloons = J.Map(Bundle.Data("local-balloon-rules"), "definition");
        readonly Dictionary<string, object> balloonEffects = J.Map(J.Map(Bundle.Data("local-balloon-effects"), "definition"), "effect");

        public Performance(string identity) { }

        public IEnumerable<KeyValuePair<string, Dictionary<string, object>>> BalloonEffects(Dictionary<string, object> state)
        {
            // 气球加成只是登录后的一条提示推送；任何一环缺数据都必须安静跳过，
            // 否则会把整条登录完成应答变成 10001，客户端直接卡在登录。
            object preset, balloonMap, ball, rulesValue;
            if (!state.TryGetValue("itemPresetOn", out preset) || !(preset is Dictionary<string, object>)) yield break;
            if (!((Dictionary<string, object>)preset).TryGetValue("itemMap", out balloonMap) || !(balloonMap is Dictionary<string, object>)) yield break;
            if (!((Dictionary<string, object>)balloonMap).TryGetValue("Balloon", out ball) || !(ball is string)) yield break;
            string item = (string)ball;
            if (!balloons.TryGetValue("balloonDef", out rulesValue) || !(rulesValue is Dictionary<string, object>)) yield break;
            var rules = (Dictionary<string, object>)rulesValue;
            object def;
            if (!rules.TryGetValue(item, out def) || !(def is Dictionary<string, object>)) yield break;
            object stored;
            state.TryGetValue("balloon", out stored);
            var owned = stored as Dictionary<string, object>;
            int grade = 0;
            if (owned != null)
            {
                object entry;
                if (owned.TryGetValue(item, out entry) && entry is Dictionary<string, object>)
                    grade = (int)J.I(J.Get((Dictionary<string, object>)entry, "grade", 0));
            }
            var seen = new HashSet<string>();
            foreach (var tier in J.List(J.D(def), "grade").Take(grade + 1))
                foreach (var nameValue in J.List(J.D(tier), "effect"))
                {
                    string name = J.S(nameValue);
                    object effectValue;
                    if (!balloonEffects.TryGetValue(name, out effectValue) || !(effectValue is Dictionary<string, object>)) continue;
                    var effect = (Dictionary<string, object>)effectValue;
                    var tiers = J.List(effect, "grade");
                    if (grade >= tiers.Count) continue;
                    if (J.S(J.Get(effect, "raceType", "")).ToLowerInvariant() == "speed" && seen.Add(name))
                        yield return new KeyValuePair<string, Dictionary<string, object>>(name, J.D(tiers[grade]));
                }
        }

        public Dictionary<string, object> BalloonNotice(Dictionary<string, object> state)
        {
            var param = J.M();
            var names = J.L();
            foreach (var pair in BalloonEffects(state))
            {
                names.Add(pair.Key);
                foreach (var p in J.Map(pair.Value, "param")) param[p.Key] = J.N(J.Get(param, p.Key, 0)) + J.N(p.Value);
            }
            return J.M("_type", "PcBalloonEffectUpdated", "balloonEffect", J.M("param", param, "effect", names));
        }

        /// <summary>
        /// 只放行语义为“增益叠加”的字段。
        ///
        /// 采样表里存的是整台车的真实车身，直接当增量发出去会把“车存在的前提”一起改掉：
        /// 实测下发过 Mass=0（质量归零）、maxSteerDeg=0（转向归零）、
        /// useTransformBooster=true / bTransformAutoCharge=true（客户端去加载变形模型）。
        /// 结果就是进赛道时车加载不出来，紧接着
        /// EXCEPTION_ACCESS_VIOLATION reading 0x48 闪退。
        ///
        /// 所以这里只保留“只会让车更好开、不会改变车是否存在”的字段；
        /// 其余字段一律丢弃（丢弃 = 打包成 0 = 沿用频道基线，等于没改）。
        /// </summary>
        /// <summary>
        /// 车身参数默认开启真实值。
        ///
        /// 旧实现默认返回空集合，Sanitize 于是在没人设 REBIRTH_BODY 时把整车参数
        /// 全部删光，发出去的永远是全零增量——这正是「升级/加齿轮都没有任何手感变化」
        /// 的根因。更糟的是网关同一请求还会先推一帧真实车身、再推这一帧全零，
        /// 后者把前者覆盖掉，等于把改装结果直接抹掉。
        ///
        /// 现在默认放行全部性能字段，只有结构性布尔开关不能当增量下发：
        /// 采样表里每台车的 useTransformBooster 都是 true，一旦下发客户端会去加载
        /// 变形模型，车体加载不出来就 0x48 崩溃。这个字段在 KartBodies.Build 里
        /// 已经固定为 false，这里再兜一次底。
        /// 万一某台车仍有问题，可设 REBIRTH_BODY=off 退回旧的全零模式。
        /// </summary>
        static readonly HashSet<string> ForbiddenDeltas = new HashSet<string>(StringComparer.Ordinal)
        {
            "useTransformBooster"
        };

        internal static void Sanitize(Dictionary<string, object> fields)
        {
            string mode = (Environment.GetEnvironmentVariable("REBIRTH_BODY") ?? "").Trim().ToLowerInvariant();
            if (mode == "off" || mode == "safe") { fields.Clear(); return; }
            foreach (string key in fields.Keys.ToList())
            {
                if (ForbiddenDeltas.Contains(key)) { fields[key] = false; continue; }
                object raw = fields[key];
                if (raw is bool) continue;
                float value = Convert.ToSingle(raw, CultureInfo.InvariantCulture);
                // NaN/Inf 会让客户端物理求解直接炸，宁可不发。
                if (Single.IsNaN(value) || Single.IsInfinity(value)) fields.Remove(key);
            }
        }

        public Dictionary<string, object> Payload(Dictionary<string, object> state, string kart = null)
        {
            kart = kart ?? J.S(J.Map(J.Map(state, "itemPresetOn"), "itemMap")["Kart"]);
            var upgrades = J.Map(state, "ownKartsUpgradeInfo");
            if (String.IsNullOrEmpty(kart) || !upgrades.ContainsKey(kart)) throw new PerformanceUnavailable("该车型尚无本地玩家配置");
            var gears = J.Map(J.Map(J.Map(upgrades, kart), "gearInfo"), "gearSettings");
            // 没有该车参数时不能报错：报错会连累扫码/进图整条应答失败（表现为卡加载）。
            // 退回全零增量——等于沿用频道基线，至少能正常开，只是手感不是这台车的。
            var fields = KartBodies.Build(kart, gears);
            if (fields == null) return J.M("speedBodyParamStr", RaceBody.Sealed(null, Shared), "itemBodyParamStr", "");
            Sanitize(fields);
            if (fields.Count == 0) return J.M("speedBodyParamStr", RaceBody.Sealed(null, Shared), "itemBodyParamStr", "");

            // 气球加成同样是「叠加增量」，直接落在同一批字段上。
            foreach (var effect in BalloonEffects(state))
                foreach (var p in J.Map(effect.Value, "bodyParam"))
                {
                    if (!J.Truth(p.Value) || !fields.ContainsKey(p.Key)) continue;
                    if (p.Value is bool) fields[p.Key] = J.Truth(fields[p.Key]) || J.Truth(p.Value);
                    else fields[p.Key] = Convert.ToSingle(fields[p.Key], CultureInfo.InvariantCulture) + J.N(p.Value);
                }
            return J.M("speedBodyParamStr", RaceBody.Sealed(fields, Shared), "itemBodyParamStr", "");
        }

        static readonly HashSet<string> PushRequests = new HashSet<string>(new[]
        {
            "PqLoginComplete","PqItemPresetOnUpdate","PqItemPresetLoad","PqKartGearSet","PqKartGearReset","PqKartUpgrade","PqBalloonUpgrade"
        });

        public void Apply(Dictionary<string, object> state, Dictionary<string, object> request, Dictionary<string, object> response)
        {
            string t = J.S(request["_type"]);
            if (t == "PqLogin") response["sharedValue"] = Shared;
            // 车身帧统一由 Gateway 的 RaceBody.Needed 在应答之前主动推送。
            // 这里曾经再推一帧 _localPerformancePush：它经过 Sanitize 后是空的，
            // 后发覆盖先发的真实车身，直接把齿轮/升级效果抹掉，所以不再重复推。
            if (t == "PqApplySpeedBodyParamForSingleRace")
            {
                J.Put(response, Payload(state, J.Get(request, "kartItemId") as string));
                response["_type"] = "PrApplySpeedBodyParamForSingleRace";
                response["result"] = J.M("code", 0);
                response["desc"] = "";
            }
            else if (t == "PqTimeAttackPrepare" || t == "PqTimeAttackStart")
            {
                // 计时赛全程不会单独发 ApplySpeedBodyParamForSingleRace，
                // 车身参数只能挂在 Prepare / Start 的应答里，否则客户端停在加载界面。
                J.Put(response, Payload(state));
            }
        }
    }
}
