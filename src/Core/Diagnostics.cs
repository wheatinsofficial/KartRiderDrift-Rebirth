using System;

namespace Rebirth
{
    /// <summary>
    /// 仅用于排障的运行时开关，全部走环境变量，默认全关（正常玩法不受影响）。
    /// 目的：能在不重新编译的前提下，逐项隔离“登录后客户端主动断开”的原因。
    /// </summary>
    static class Diagnostics
    {
        static bool Flag(string name)
        {
            string value = null;
            try { value = Environment.GetEnvironmentVariable(name); } catch { }
            return value != null && value.Length > 0 && value != "0";
        }

        /// <summary>REBIRTH_QUIET_LOGIN=1：登录完成后不推送任何通知包（快捷聊天/气球/车身参数）。</summary>
        public static bool QuietLogin { get { return Flag("REBIRTH_QUIET_LOGIN"); } }

        /// <summary>REBIRTH_QUIET_BODY=1：只在客户端主动请求车身参数时才下发，不主动推。</summary>
        public static bool QuietBody { get { return Flag("REBIRTH_QUIET_BODY"); } }

        /// <summary>
        /// REBIRTH_DYN=full：动态数据（TextLocalization/活动/buff 等）按本地表下发。
        /// 默认只回“无数据”空壳 —— 实测客户端在大厅阶段只要求字段齐全，
        /// 跨版本的动态数据内容反而会被判成非法负载。
        /// </summary>
        public static bool DynDataFull
        {
            get
            {
                string value = null;
                try { value = Environment.GetEnvironmentVariable("REBIRTH_DYN"); } catch { }
                return value != null && value.Equals("full", StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// REBIRTH_MINIMAL=1：除认证与登录外，所有应答只回 `_type + code:0`，不带任何数据。
        /// 用来二分定位“是哪一类应答内容导致客户端断开”。
        /// </summary>
        /// <summary>
        /// 动态数据放行名单：这几张表客户端离开就玩不转，按本地表真实下发。
        ///   SingleModeLoading.json —— 加载界面图定义，缺了比赛会一直停在“加载中”；
        ///   ModeLabSet            —— 模式研究所活动清单，空着就只剩上锁项；
        ///   TextLocalization      —— 服务器侧本地化词条，缺了就回退客户端内置文本。
        /// 其余表仍回空壳：跨版本内容容易被本机客户端判成非法负载。
        /// REBIRTH_DYN=full 全放行，REBIRTH_DYN=none 全空壳。
        /// </summary>
        public static bool DynAllowed(string name)
        {
            string mode = null;
            try { mode = Environment.GetEnvironmentVariable("REBIRTH_DYN"); } catch { }
            if (mode != null)
            {
                if (mode.Equals("full", StringComparison.OrdinalIgnoreCase)) return true;
                if (mode.Equals("none", StringComparison.OrdinalIgnoreCase)) return false;
            }
            if (string.IsNullOrEmpty(name)) return false;
            return name.StartsWith("SingleModeLoading", StringComparison.Ordinal)
                || name.StartsWith("ModeLabSet", StringComparison.Ordinal)
                || name.StartsWith("TextLocalization", StringComparison.Ordinal);
        }

        /// <summary>REBIRTH_LOG_BODY=1：把客户端请求体记进日志，用于查它引用了哪个物品/字段。</summary>
        public static bool LogBody { get { return Flag("REBIRTH_LOG_BODY"); } }

        /// <summary>
        /// REBIRTH_CHANNEL=none：不下发频道物理参数，按“无数据”空壳回复。
        ///
        /// 设这个是为了二分：我们按客户端构造函数还原出的 18 个浮点拼成 JSON 下发后，
        /// 客户端要完这一条就彻底静默（不再发任何请求、进度条不动）。
        /// 如果关掉这张表反而能往前走，说明问题是“数据形状”而不是“缺数据”——
        /// 客户端自己有出厂默认值，乱填一张表比不给更糟。
        /// </summary>
        public static bool ChannelOff
        {
            get
            {
                string value = null;
                try { value = Environment.GetEnvironmentVariable("REBIRTH_CHANNEL"); } catch { }
                return value != null && value.Equals("none", StringComparison.OrdinalIgnoreCase);
            }
        }

        public static bool Minimal { get { return Flag("REBIRTH_MINIMAL"); } }

        /// <summary>
        /// REBIRTH_LEAN=1：只把风险最高的几类（任务/商店/出口/动态数据）回成空壳，其余照旧。
        /// 这几类的本地表来自别的客户端版本，实测会被本机版本判成非法负载。
        /// </summary>
        public static bool Lean { get { return Flag("REBIRTH_LEAN"); } }

        /// <summary>
        /// REBIRTH_PUSH=chat,balloon,inventory：限定登录完成时推送哪几类通知包。
        /// 不设置＝全推；设成空串或 none＝全不推。用于逐项定位推送包的问题。
        /// </summary>
        public static bool PushOn(string name)
        {
            string value = null;
            try { value = Environment.GetEnvironmentVariable("REBIRTH_PUSH"); } catch { }
            if (value == null) return true;
            value = value.Trim().ToLowerInvariant();
            if (value.Length == 0 || value == "none") return false;
            return ("," + value + ",").Contains("," + name + ",");
        }
    }
}
