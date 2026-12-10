using System;
using System.Collections.Generic;

namespace Rebirth
{
    /// <summary>
    /// 本地自定义房间状态（练习场、单人模式都走这条流程）。
    ///
    /// 客户端点「自定义房间」时先发 PqCreateCustomGame，然后必须收到一份房间快照
    /// （PcCustomGame），否则界面会停在“正在创建”不动、也不会再发任何请求——
    /// 实测卡加载时客户端一条协议都不发、CPU 空转，就是缺这份快照。
    ///
    /// 这里只保存客户端自己发来的设置，原样回给界面；唯一会动手改的是两处
    /// 客户端自己解不出来的占位值（见 Profile.NormalizeRoom）。
    /// </summary>
    sealed class RoomService
    {
        // 与历史可进房版本保持一致；该客户端曾对随机 GUID 会话号触发主动断线。
        public const string LocalSessionId = "lr-room-1";
        public string SessionId;
        public Dictionary<string, object> Setting;
        public bool ObserverMode;
        public bool HideGameKey;
        public long ReadyState;
        public long PlayCount;
        public bool QuickPrepared;
        /// <summary>本房间是否已经向客户端推过完整快照；匹配流程要等 Join 后再推。</summary>
        public bool SnapshotPushed;
        /// <summary>上一次收到的设置原文。客户端会把同一份设置反复重发，
        /// 用它判断“这是不是新的设置”，避免每来一条就推一次快照把它再点燃。</summary>
        public string LastSettingBody;
        /// <summary>房间里的 AI 席位，按 slot（1..7）登记，踢出即整条删掉。</summary>
        public readonly SortedDictionary<long, AiSeat> AiSeats = new SortedDictionary<long, AiSeat>();
        /// <summary>本局可用的角色/车池（建房时按存档抽好），加 AI 时从这里随机挑。</summary>
        public readonly List<string> AiChars = new List<string>();
        public readonly List<string> AiKarts = new List<string>();

        public IEnumerable<long> AiSlots { get { return AiSeats.Keys; } }
        public int AiCount { get { return AiSeats.Count; } }

        public bool Joined { get { return SessionId != null; } }

        public void Reset()
        {
            SessionId = null;
            Setting = null;
            ObserverMode = false;
            HideGameKey = false;
            ReadyState = 0;
            PlayCount = 0;
            QuickPrepared = false;
            SnapshotPushed = false;
            LastSettingBody = null;
            AiSeats.Clear();
            AiChars.Clear();
            AiKarts.Clear();
        }

        public long NextFreeSlot()
        {
            for (long slot = 1; slot < 8; slot++)
            {
                if (!AiSeats.ContainsKey(slot)) return slot;
            }
            return -1;
        }
    }

    sealed class AiSeat
    {
        public string Name;
        public string Character;
        /// <summary>外观实际由 costume 决定（角色 id 1NN → 默认服装 2NN000001），
        /// 只发 chId 客户端不认，七个 AI 会全穿成房主那套。</summary>
        public string Costume;
        public string Kart;
    }

}
