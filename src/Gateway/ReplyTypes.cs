using System.Collections.Generic;

namespace Rebirth
{
    /// 客户端认可的“请求类型 -> 应答类型”对照表。
    /// 客户端会严格校验应答 _type，写错直接判坏帧并关闭会话。
    static class ReplyTypes
    {
        static readonly Dictionary<string, string> Map = new Dictionary<string, string>
        {
            { "PqAccountLinkCheck", "PrAccountLinkCheck" },
            { "PqAccumLevelUpReward", "PrAccumLevelUpReward" },
            { "PqAttendanceEventInfo", "PrAttendanceEventInfo" },
            { "PqAuthComplete", "PrAuthComplete" },
            { "PqAuthDev", "PrAuth" },
            { "PqChangeBeginnerSetting", "PrPacket" },
            { "PqCheckString", "PrCheckString" },
            // 自定义房间的应答类型：客户端类表里（从进程内存 dump 出来的 UClass 全表）
            // 只有 PrCustomGameKickedList / PrInviteCustomGame 两个专用 Pr 类，
            // 建房/加AI/踢人/准备/开赛/离开/改设置 全都没有对应的 Pr 类，
            // 所以这些回 PrPacket + result.code，房间内容靠 PcCustomGame 通知下发。
            // 曾经自拟 PrCreateCustomGame 这类名字——客户端里不存在该类型，
            // 回过去等于没应答，界面直接弹「无法进入自定义游戏」。
            { "PqCreateCustomGame", "PrPacket" },
            { "PqChangeCustomGameSetting", "PrPacket" },
            { "PqAddCustomGameAiMember", "PrPacket" },
            { "PqKickCustomGameMember", "PrPacket" },
            { "PqCustomGameSetReady", "PrPacket" },
            { "PqCustomGameKickedList", "PrCustomGameKickedList" },
            { "PqCustomGameAlive", "PrPacket" },
            { "PqCustomGameSlotOnOff", "PrPacket" },
            { "PqCustomGameSetGameData", "PrPacket" },
            { "PqCustomGameSetGameOption", "PrPacket" },
            { "PqCustomGameSetPlatformSession", "PrPacket" },
            { "PqSwapCustomGameMemberSlot", "PrPacket" },
            { "PqPromoteCustomGameMaster", "PrPacket" },
            { "PqCustomGameMessage", "PrPacket" },
            { "PqCustomGameRoomKeyOnOff", "PrPacket" },
            { "PqPartyJoinCustomGame", "PrPartyJoinCustomGame" },
            { "PqRegisterMatch", "PrRegisterMatch" },
            { "PqJoinCustomGame", "PrPacket" },
            { "PqPlayCustomGame", "PrPacket" },
            { "PqPreStartTrackSel", "PrPacket" },
            { "PqLeaveCustomGame", "PrPacket" },
            { "PqAbortCustomGame", "PrPacket" },
            { "PqClientTMI", "PrPacket" },
            { "PqCumulativePlayInfo", "PrCumulativePlayInfo" },
            { "PqEcho", "PrEcho" },
            { "PqGetAchievementInfo", "PrGetAchievementInfo" },
            { "PqGetCommunicationFavorites", "PrGetCommunicationFavorites" },
            { "PqGetEventChallengeInfo", "PrGetEventChallengeInfo" },
            { "PqGetGnmMeta", "PrGetGnmMeta" },
            { "PqGetGrandPrixData", "PrGetGrandPrixData" },
            { "PqGetGrowthQuestInfo", "PrGetGrowthQuestInfo" },
            { "PqGetLevelUpRewardData", "PrGetLevelUpRewardData" },
            { "PqGetMail", "PrGetMail" },
            { "PqGetPublicDynData", "PrGetPublicDynData" },
            { "PqGetRegularGrandPrixData", "PrGetRegularGrandPrixData" },
            { "PqGetReportCount", "PrGetReportCount" },
            { "PqGetServerEndpoint", "PrGetServerEndpoint" },
            { "PqGetStickerStockDownloadList", "PrGetStickerStockDownloadList" },
            { "PqGetTrophy", "PrGetTrophy" },
            { "PqGfsTicket", "PrGfsTicket" },
            { "PqInventory", "PrInventory" },
            { "PqItemPresetDelete", "PrItemPresetDelete" },
            { "PqItemPresetLoad", "PrItemPresetLoad" },
            { "PqItemPresetOnUpdate", "PrItemPresetOnUpdate" },
            { "PqItemPresetSave", "PrItemPresetSave" },
            { "PqItemPresetUpdateName", "PrItemPresetUpdateName" },
            { "PqKartGearReset", "PrKartGearReset" },
            { "PqKartGearSet", "PrKartGearSet" },
            { "PqKartUpgrade", "PrKartUpgrade" },
            { "PqUseSkillPointItem", "PrUseSkillPointItem" },
            { "PqUseSkillPointItemJ", "PrUseSkillPointItem" },
            { "PqLicenseClear", "PrLicenseClear" },
            { "PqLicenseStart", "PrLicenseStart" },
            { "PqLiveryDBUpdate", "PrLiveryDBUpdate" },
            { "PqLiveryDelete", "PrLiveryDelete" },
            { "PqLiveryRefresh", "PrLiveryRefresh" },
            { "PqLiveryStickerDelete", "PrLiveryStickerDelete" },
            { "PqLiveryStickerUpdate", "PrLiveryStickerUpdate" },
            { "PqLiveryUpdate", "PrLiveryUpdate" },
            { "PqLogin", "PrLogin" },
            { "PqLoginComplete", "PrPacket" },
            { "PqLogout", "PrPacket" },
            { "PqMyInfo", "PrMyInfo" },
            // 内存类表里确认过这对类名：PqUserInfo → PrUserInfo（简介 / 个人信息页的取数请求）。
            // 以前没登记，被当成 PrPacket 空壳回，页面就只能显示自带的占位值 LV00 / 1000000。
            { "PqUserInfo", "PrUserInfo" },
            { "PqOptionSettingUpdate", "PrPacket" },
            { "PqOutletInfo", "PrOutletInfo" },
            { "PqPreAuth", "PrPacket" },
            { "PqQuest", "PrQuest" },
            { "PqRegisterRecentActivity", "PrRegisterRecentActivity" },
            { "PqReplayList", "PrReplayList" },
            { "PqSendMobileFunnelLogin", "PrPacket" },
            { "PqServerTime", "PrServerTime" },
            { "PqSetClientStage", "PrSetClientStage" },
            { "PqSetQuickMatchData", "PrPacket" },
            { "PqShopAllProductList", "PrShopAllProductList" },
            { "PqShopBalanceKrPc", "PrShopBalanceKrPc" },
            { "PqShopBalanceNxA", "PrShopBalanceNxA" },
            { "PqShopKoinProductList", "PrShopKoinProductList" },
            { "PqShopPurchase", "PrPacket" },
            { "PqSignedUrl", "PrSignedUrl" },
            { "PqTimeAttackGetNearbyRankers", "PrTimeAttackGetNearbyRankers" },
            { "PqTimeAttackGetRankVersion", "PrTimeAttackGetRankVersion" },
            { "PqTimeAttackGetRankers", "PrTimeAttackGetRankers" },
            { "PqTimeAttackGetRecords", "PrTimeAttackGetRecords" },
            { "PqTimeAttackGetTracks", "PrTimeAttackGetTracks" },
            { "PqReadyGame", "PrPacket" },
            { "PqCancelMatch", "PrPacket" },
            { "PqTimeAttackPrepare", "PrPacket" },
            { "PqTimeAttackStart", "PrTimeAttackStart" },
            { "PqTimeAttackUpdate", "PrTimeAttackUpdate" },
            { "PqTutorialComplete", "PrTutorialComplete" },
            { "PqTutorialRecord", "PrTutorialRecord" },
            { "PqTutorialStart", "PrTutorialStart" },
            { "PqUpdatePlatformStore", "PrUpdatePlatformStore" },
            { "PqVivoxLoginToken", "PrVivoxLoginToken" },
        };

        public static string For(string request, string fallback)
        {
            string value;
            return Map.TryGetValue(request, out value) ? value : fallback;
        }

        /// <summary>
        /// 房间类请求的应答名。留一个开关：万一某个客户端版本只认通用 PrPacket，
        /// 设 REBIRTH_ROOM_REPLY=packet 就能立刻退回，不必重新编译。
        /// </summary>
        public static string Room(string request)
        {
            string mode = null;
            try { mode = System.Environment.GetEnvironmentVariable("REBIRTH_ROOM_REPLY"); } catch { }
            if (mode != null && mode.Trim().Equals("packet", System.StringComparison.OrdinalIgnoreCase)) return "PrPacket";
            return For(request, "PrPacket");
        }

        /// <summary>是否登记过该请求。用于把“客户端新发了没见过的请求”写进日志。</summary>
        public static bool Has(string request) { return Map.ContainsKey(request); }
    }
}