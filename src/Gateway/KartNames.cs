using System;
using System.Collections.Generic;

namespace Rebirth
{
    /// <summary>
    /// 车辆显示名。
    ///
    /// 线上的车辆标识是 `Kart:401000228` 这种编号，客户端车库里的中文名来自它自己的
    /// 本地化表（Game.locres 的 `Item_Kart:&lt;id&gt;_NAME` 词条）。启动器没有那套运行时，
    /// 所以把这张对照表导出成 assets/data/kart-names.json 随包走：
    /// 键是线上标识，值是客户端同一套词条里的中文名。
    ///
    /// 表覆盖 401（车身）、406/408 等（部件）；部件名自带“轮胎/车牌”后缀，
    /// 车库只列车型定义里存在的车辆，这些部件不会出现在界面上。
    /// 查不到就退回编号——界面上永远不留空白。
    /// </summary>
    static class KartNames
    {
        static bool loaded;
        static Dictionary<string, string> names;

        static void Load()
        {
            if (loaded) return;
            loaded = true;
            try { names = new Dictionary<string, string>(); 
                  var root = Bundle.Data("kart-names");
                  foreach (var pair in J.Map(root, "names"))
                      names[pair.Key] = J.S(pair.Value);
            }
            catch (Exception)
            {
                names = null;
            }
        }

        /// <summary>本地化名；没有对应词条时返回 null。</summary>
        public static string Of(string kartId)
        {
            Load();
            if (names == null || String.IsNullOrEmpty(kartId)) return null;
            string value;
            return names.TryGetValue(kartId, out value) && !String.IsNullOrWhiteSpace(value) ? value : null;
        }

        /// <summary>界面上显示的文字：有名用名，没名用编号。</summary>
        public static string Display(string kartId)
        {
            return Of(kartId) ?? (kartId ?? "");
        }

        /// <summary>只取编号数字部分，用于在名字下面做小字备注。</summary>
        public static string ShortId(string kartId)
        {
            if (String.IsNullOrEmpty(kartId)) return "";
            int colon = kartId.IndexOf(':');
            return colon >= 0 && colon + 1 < kartId.Length ? kartId.Substring(colon + 1) : kartId;
        }

        public static int Count { get { Load(); return names == null ? 0 : names.Count; } }
    }
}
