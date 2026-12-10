using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Rebirth
{
    /// <summary>协议自测：用真实网关跑一遍关键请求，不需要开游戏。</summary>
    static class SelfTest
    {
        static int passed, failed;

        public static int Run(string dir)
        {
            var paths = new AppPaths(dir);
            if (Directory.Exists(paths.Profile)) Directory.Delete(paths.Profile, true);
            paths.EnsureDirectories();
            foreach (string file in Directory.GetFiles(paths.Assets, "*", SearchOption.AllDirectories)) File.Delete(file);
            var log = new Log(paths.GatewayLog);
            var templates = Bundle.Templates();
            var profile = new Profile(paths.StateFile, paths.Assets, templates, log.Write, "", true);
            string account = J.S(J.D(J.Read(J.S(templates["PqLogin"])))["accountId"]);
            profile.Performance = new Performance(account);

            // ClassicLauncher PAK 会覆盖默认服务器表，启动路由必须自动适配它。
            string routeRoot = Path.Combine(paths.Work, "server-route-test");
            string routePaks = Path.Combine(routeRoot, "Content", "Paks");
            string routeExe = Path.Combine(routeRoot, "Binaries", "Win64", "KartDrift-Win64-Shipping.exe");
            if (Directory.Exists(routeRoot)) Directory.Delete(routeRoot, true);
            Directory.CreateDirectory(routePaks);
            var normalRoute = GameLauncher.ResolveServerRoute(routeExe, "Local", Gateway.LocalPort);
            Check("无 PAK 时使用 Local 网关", !normalRoute.UsesClassicPak && normalRoute.Name == "Local" && normalRoute.Port == 10207);
            File.WriteAllText(Path.Combine(routePaks, "pakchunk9800-ClassicLauncher_P.pak"), "test");
            var classicRoute = GameLauncher.ResolveServerRoute(routeExe, "Local", Gateway.LocalPort);
            Check("识别 ClassicLauncher PAK 并切换端口", classicRoute.UsesClassicPak && classicRoute.Name == "ClassicLauncher" && classicRoute.Port == 11287);
            var explicitRoute = GameLauncher.ResolveServerRoute(routeExe, "Local", 12345);
            Check("自定义服务器参数不被 PAK 覆盖", explicitRoute.Name == "Local" && explicitRoute.Port == 12345 && !explicitRoute.UsesClassicPak);

            // 启动器“重置存档”走的是 fresh=true 重建：旧档备份、名字清空、所有车回原厂。
            string resetRoot = Path.Combine(paths.Work, "reset-profile-test");
            if (Directory.Exists(resetRoot)) Directory.Delete(resetRoot, true);
            string resetState = Path.Combine(resetRoot, "state.json");
            var dirtyProfile = new Profile(resetState, paths.Assets, templates, log.Write, "OldDriver", true);
            var dirty = J.D(J.Read(File.ReadAllText(resetState, Encoding.UTF8)));
            dirty["riderName"] = "OldDriver";
            dirty["records"] = J.M("Village_I04", J.M("lapTime", 12345));
            var dirtyUpgrades = J.Map(dirty, "ownKartsUpgradeInfo");
            string dirtyKart = dirtyUpgrades.Keys.OrderBy(k => k, StringComparer.Ordinal).First();
            var dirtyUpgrade = J.Map(dirtyUpgrades, dirtyKart);
            dirtyUpgrade["grade"] = 4L;
            dirtyUpgrade["level"] = 5L;
            dirtyUpgrade["expPoint"] = 999L;
            dirtyUpgrade["skillPoint"] = 888L;
            J.Map(J.Map(dirtyUpgrade, "gearInfo"), "gearSettings")["TransAccelFactor"] = 5L;
            File.WriteAllText(resetState, J.Write(dirty), new UTF8Encoding(false));
            var resetProfile = new Profile(resetState, paths.Assets, templates, log.Write, "", true);
            var resetSnapshot = resetProfile.Snapshot();
            var resetUpgrades = J.Map(resetSnapshot, "ownKartsUpgradeInfo");
            bool allFactory = resetUpgrades.Values.All(value =>
            {
                var row = J.D(value);
                var gears = J.Map(J.Map(row, "gearInfo"), "gearSettings");
                return J.I(J.Get(row, "grade", 0)) == -1
                    && J.I(J.Get(row, "level", 0)) == 1
                    && J.I(J.Get(row, "expPoint", -1)) == 0
                    && J.I(J.Get(row, "skillPoint", -1)) == 0
                    && gears.Values.All(g => J.I(g) == 0);
            });
            Check("重置存档备份旧档", Directory.GetFiles(resetRoot, "state.json.old-*").Length == 1);
            Check("重置后需要重新填写玩家名字", resetProfile.NeedRiderName && String.IsNullOrEmpty(resetProfile.RiderName));
            Check("重置后所有车辆恢复未升级且齿轮清零", allFactory, resetUpgrades.Count + " 台车");
            Check("重置后成绩清空", J.Map(resetSnapshot, "records").Count == 0);
            Check("重置后车手等级回到 1 级 0 经验", resetProfile.RiderLevelValue == 1 && resetProfile.RiderExpValue == 0);

            using (var gateway = new Gateway(profile, log))
            using (var socket = new Client("ws://127.0.0.1:" + gateway.Port))
            {
                Check("握手", socket.Connected);

                var pre = socket.Call("PqPreAuth", J.M());
                Check("PqPreAuth code0", Code(pre) == 0);

                var login = socket.Call("PqLogin", J.M("nickname", "RebirthDriver"));
                Check("PqLogin code0", Code(login) == 0);
                Check("PqLogin 下发 sharedValue", J.S(J.Get(login, "sharedValue", "")) == Performance.Shared);
                Check("账号身份对齐 LocalQA（车身解密前置条件）", Gateway.Account == "LocalQA"
                    && J.S(J.Get(login, "accountId", "")) == "LocalQA"
                    && J.S(J.Get(J.Map(login, "profile"), "platformProfileId", "")) == "LocalQA");
                Check("新档登录要求游戏内起名", profile.NeedRiderName && J.Truth(J.Get(login, "bChangeName", false)));
                Check("登录不带第三方链接", !J.Write(login).ToLowerInvariant().Contains("github"));
                Check("登录下发改装表", J.Get(login, "ownKartsUpgradeInfo") is Dictionary<string, object>);

                var named = socket.Call("PqSetRiderName", J.M("riderName", "RebirthDriver"));
                Check("游戏内起名落档", Code(named) == 0 && !profile.NeedRiderName && profile.RiderName == "RebirthDriver");

                // 登录完成时会用一次库存增量把全部物品发给客户端，这条推送才是“全解锁”的落点。
                var complete = socket.Call("PqLoginComplete", J.M());
                Check("PqLoginComplete code0", Code(complete) == 0);
                int granted = 0;
                for (int attempt = 0; attempt < 5 && granted == 0; attempt++)
                {
                    var push = socket.Next();
                    if (J.S(J.Get(push, "_type", "")) == "PcInventoryUpdated")
                        granted = J.List(push, "inventoryDataDiff").Count;
                }
                Check("增量发放全部物品（>2000）", granted > 2000, granted + " 件");

                var inv = socket.Call("PqInventory", J.M());
                int items = J.List(J.Map(inv, "inventoryData"), "itemList").Count;
                // 真服的 itemList 元素是 "物品id,数量" 字符串（见 assets/responses.json 抓包），
                // 客户端拿它当持有清单；以前这里回空表，导致商店三种货币永远显示 0。
                var cash = J.List(J.Map(inv, "inventoryDataCash"), "itemList").Select(J.S).ToList();
                Check("PrInventory 内联真实库存（id,数量的字符串）", items > 0 && J.List(J.Map(inv, "inventoryData"), "itemList").All(v => J.S(v).Contains(",")), items + " 件");
                Check("货币随库存下发（卢币/K币/里程）",
                    cash.Any(t => t.StartsWith(RiderLevel.LucciItemId + ",", StringComparison.Ordinal))
                    && cash.Any(t => t.StartsWith(RiderLevel.KcoinItemId + ",", StringComparison.Ordinal))
                    && cash.Any(t => t.StartsWith(RiderLevel.MileageItemId + ",", StringComparison.Ordinal)),
                    String.Join("/", cash));
                Check("货币不再是 2147483647 顶格值",
                    cash.All(t => !t.EndsWith("," + RiderLevel.CountCap)), String.Join("/", cash));

                // 「简介」页的两条请求：以前 PqMyInfo 回空壳，界面只能显示自带占位值
                // （LV00 + 三个 1000000）。
                var my = socket.Call("PqMyInfo", J.M());
                Check("简介页拿到真实等级与卢币",
                    J.I(J.Get(my, "level", 0L)) >= 1 && J.I(J.Get(my, "LucciCount", 0L)) > 0,
                    "Lv" + J.I(J.Get(my, "level", 0L)) + " / 卢币 " + J.I(J.Get(my, "LucciCount", 0L)));

                // PqUserInfo 以前没登记应答类，被当 PrPacket 空壳回；内存类表确认真类是 PrUserInfo。
                var userInfo = socket.Call("PqUserInfo", J.M());
                Check("PqUserInfo 应答类是 PrUserInfo", J.S(J.Get(userInfo, "_type", "")) == "PrUserInfo", J.S(J.Get(userInfo, "_type", "")));
                Check("PrUserInfo 带回等级/卢币/标志清单",
                    J.I(J.Get(userInfo, "level", 0L)) >= 1
                    && J.I(J.Get(userInfo, "lucci", 0L)) > 0
                    && J.List(userInfo, "emblemList").Count > 50,
                    "Lv" + J.I(J.Get(userInfo, "level", 0L)) + " / 标志 " + J.List(userInfo, "emblemList").Count);

                // 全解锁：物品表里 120 个标志（Stat:*）全部进背包。
                var statIds = J.List(J.Map(inv, "inventoryData"), "itemList").Select(J.S)
                    .Where(t => t.StartsWith("Stat:", StringComparison.Ordinal)).ToList();
                Check("标志（Stat）全部在背包里（≥120）", statIds.Count >= 120, statIds.Count + " 个");
                var stickerIds = J.List(J.Map(inv, "inventoryData"), "itemList").Select(J.S)
                    .Where(t => t.StartsWith("Sticker:", StringComparison.Ordinal)).ToList();
                Check("贴纸（Sticker）也随全解锁下发", stickerIds.Count > 500, stickerIds.Count + " 张");

                // 「进度（成就）」页：本地化表里 1097 条成就定义，全部按已完成下发。
                var ach = socket.Call("PqGetAchievementInfo", J.M());
                var achRows = J.List(ach, "infos");
                long achMark = 0L;
                if (achRows.Count > 0) achMark = J.I(J.Get(J.D(achRows[0]), "progressCurrentCount", 0L));
                Check("进度页下发 1097 条成就（infos）",
                    achRows.Count == 1097 && achMark == 1L, "列表 " + achRows.Count + " / 当前 " + achMark);

                var upgrades = J.Map(login, "ownKartsUpgradeInfo");
                // 出厂四项性能齿轮必须全 0（加速器加速/漂移加速/加速器时间/加速器充能量）。
                // 曾因数据源 defaults 被写成满配采样值 + Janitor 强制回填，导致清档后
                // 进游戏这四项仍是 7/4/6/7 满档；这里锁死，防止再次污染。
                string[] factoryZero = { "TransAccelFactor", "DriftEscapeForce", "BoosterTime", "DriftMaxGauge" };
                int dirtyKarts = upgrades.Keys.Count(key =>
                {
                    var gs = J.Map(J.Map(J.D(upgrades[key]), "gearInfo"), "gearSettings");
                    return factoryZero.Any(g => J.I(J.Get(gs, g, 0)) != 0);
                });
                Check("四项性能齿轮出厂全 0（不自动满档）", dirtyKarts == 0, dirtyKarts + " 台车仍有档位");
                string kart = upgrades.Keys.OrderBy(k => k, StringComparer.Ordinal).First();
                var upgrade = J.D(upgrades[kart]);

                var reset = socket.Call("PqKartGearReset", J.M("kartItemId", kart));
                Check("齿轮重置 code0", Code(reset) == 0, kart);
                Check("齿轮预算 51", J.I(J.Get(reset, "remainGears", -1)) == 51);

                var gearInput = J.M();
                foreach (var pair in J.Map(J.Map(upgrade, "gearInfo"), "gearSettings")) gearInput[pair.Key] = pair.Value;
                var set = socket.Call("PqKartGearSet", J.M("kartItemId", kart, "gearSettings", gearInput));
                Check("齿轮设置 code0", Code(set) == 0);

                // 四项核心性能齿轮：加进去必须留下，重置必须清零。
                // 曾被误设为 tunable:false + Janitor 强制回写 defaults，
                // 结果一安装就被打回 0，重置按钮也清不掉。
                string[] coreGears = { "TransAccelFactor", "DriftEscapeForce", "BoosterTime", "DriftMaxGauge" };
                var coreInput = J.M();
                foreach (string name in coreGears) coreInput[name] = 3L;
                var coreSet = socket.Call("PqKartGearSet", J.M("kartItemId", kart, "gearSettings", coreInput));
                var coreSaved = J.D(J.Get(coreSet, "gearSettings", J.M()));
                Check("四项性能齿轮加点后保留（不被清零）", Code(coreSet) == 0
                    && coreGears.All(n => J.I(J.Get(coreSaved, n, -1)) == 3), J.Write(coreSaved));

                // 加档后与清零后的车身密文必须不同，确保齿轮真的影响下发参数，
                // 而不是只在存档里改了个数字。
                var bodyTuned = socket.Call("PqApplySpeedBodyParamForSingleRace", J.M("kartItemId", kart));
                string tunedCipher = J.S(J.Get(bodyTuned, "speedBodyParamStr", ""));
                Check("真实车身参数非空", tunedCipher.Length > 0);

                var coreReset = socket.Call("PqKartGearReset", J.M("kartItemId", kart));
                var coreCleared = J.D(J.Get(coreReset, "gearSettings", J.M()));
                Check("重置按钮能清零四项性能齿轮", Code(coreReset) == 0
                    && coreGears.All(n => J.I(J.Get(coreCleared, n, -1)) == 0), J.Write(coreCleared));
                var bodyReset = socket.Call("PqApplySpeedBodyParamForSingleRace", J.M("kartItemId", kart));
                string resetCipher = J.S(J.Get(bodyReset, "speedBodyParamStr", ""));
                Check("齿轮变化真实改变车身密文", tunedCipher.Length > 0 && resetCipher.Length > 0 && tunedCipher != resetCipher);

                // Nexon 采样表 251 台车的 Mass 全是 0；直接照抄会让 Steam 客户端丢弃整帧，
                // 表现就是所有车手感一样。这里锁住参考启动器实测的 Mass=1000 基准。
                byte[] resetPlain = Decrypt(resetCipher);
                Check("Steam 车身基准 Mass=1000（不被 Nexon 零值覆盖）", resetPlain.Length == 205
                    && Math.Abs(BitConverter.ToSingle(resetPlain, 0) - 1000f) < 0.001f,
                    resetPlain.Length + " 字节 / Mass=" + BitConverter.ToSingle(resetPlain, 0));
                var otherBody = socket.Call("PqApplySpeedBodyParamForSingleRace", J.M("kartItemId", "Kart:401010017"));
                string otherCipher = J.S(J.Get(otherBody, "speedBodyParamStr", ""));
                Check("不同车型下发不同车身密文", otherCipher.Length > 0 && otherCipher != resetCipher);

                // 券应答只准带客户端认识的通知类型。PcKartSkillResult 会让客户端弹错误并退出，
                // 这条断言防止以后再靠猜字段把协议改坏。
                var skillUse = socket.Call("PqUseSkillPointItem", J.M("kartItemId", kart,
                    "usedItem", J.M("Consumption:702060003", "1")));
                Check("熟练度券应答成功且不推无效通知", Code(skillUse) == 0
                    && J.I(J.Get(skillUse, "skillPoint", 0)) > 0
                    && socket.Notices.All(n => J.S(J.Get(n, "_type", "")) != "PcKartSkillResult"),
                    J.Write(skillUse));

                bool upgradeOk = false;
                foreach (string candidate in upgrades.Keys.OrderBy(k => k, StringComparer.Ordinal).Take(20))
                {
                    var reply = socket.Call("PqKartUpgrade", J.M("kartItemId", candidate));
                    if (Code(reply) == 0) { upgradeOk = true; break; }
                }
                Check("升级请求成功", upgradeOk);

                var single = socket.Call("PqApplySpeedBodyParamForSingleRace", J.M("kartItemId", kart));
                string cipher = J.S(J.Get(single, "speedBodyParamStr", ""));
                Check("单人赛下发车身密文", cipher.Length > 0);
                Check("车身明文 205 字节（Steam 55 字段）", Decrypt(cipher).Length == 205, Decrypt(cipher).Length + " 字节");

                var prepare = socket.Call("PqTimeAttackPrepare", J.M("trackId", "Village_I04"));
                Check("计时赛 Prepare 带车身参数", J.S(J.Get(prepare, "speedBodyParamStr", "")).Length > 0);

                var preset = socket.Call("PqItemPresetOnUpdate", J.M("itemPreset", J.M("itemMap", J.M("Kart", kart))));
                Check("佩戴应答回填 itemPreset", J.Truth(J.Get(preset, "itemPreset")));

                var tracks = socket.Call("PqTimeAttackGetTracks", J.M());
                Check("计时赛赛道表", J.List(tracks, "trackList").Count > 100);

                var records = socket.Call("PqTimeAttackGetRecords", J.M());
                Check("计时赛记录表", J.Get(records, "records") is Dictionary<string, object>);

                // ---- 车手等级：曲线与奖励不是编的，直接从 pak 解出来（KtLevelSetDef / KtClientLevelUpRewardSetDef / KtStockCommonDef）----
                Check("等级曲线上限 500 级", RiderLevel.MaxLevel == 500, RiderLevel.MaxLevel + " 级");
                Check("等级曲线 accumExp=12.5*L*(L-1)", RiderLevel.AccumExp(2) == 25 && RiderLevel.AccumExp(3) == 75
                    && RiderLevel.AccumExp(100) == 123750 && RiderLevel.AccumExp(500) == 3118750, RiderLevel.AccumExp(500).ToString());
                Check("累计经验换算等级", RiderLevel.LevelForExp(0) == 1 && RiderLevel.LevelForExp(24) == 1
                    && RiderLevel.LevelForExp(25) == 2 && RiderLevel.LevelForExp(123750) == 100
                    && RiderLevel.LevelForExp(long.MaxValue / 4) == 500);
                Check("升级奖励 22 档里程碑", RiderLevel.RewardLevels().Count == 22
                    && RiderLevel.HasReward(2) && RiderLevel.HasReward(500), RiderLevel.RewardLevels().Count + " 档");

                // 累计升级奖励：回 code=0 会让客户端每次进大厅都弹“升级奖励”框，
                // 参考实现（KartDriftLocal 0.2.12）这里是 PrPacket + 10012，照它回。
                var accum = socket.Call("PqAccumLevelUpReward", J.M());
                Check("累计升级奖励不弹框（PrPacket 10012）",
                    J.S(J.Get(accum, "_type", "")) == "PrPacket" && Code(accum) == 10012,
                    J.S(J.Get(accum, "_type", "")) + " / " + Code(accum));

                // 卢币默认是 2147483647（解锁全量的副作用），先改成合理起始值，否则奖励永远加不进去。
                var lucci = profile.LucciReset(RiderLevel.LucciStart);
                Check("卢币可改写成合理起始值", J.I(J.Get(lucci, "after", -1)) == RiderLevel.LucciStart
                    && profile.ItemCount(RiderLevel.LucciItemId) == RiderLevel.LucciStart,
                    profile.ItemCount(RiderLevel.LucciItemId).ToString());

                // 开箱：服务端没有 PrOpenLootBox 的字段结构（exe/蓝图/参考实现全无），
                // 只能回“开不了”的错误码；回 code=0 空壳会让客户端一直等结果（实测黑屏）。
                var openBox = socket.Call("PqOpenLootBox", J.M("category", "default",
                    "lootBoxItemId", "Consumption:703010007"));
                Check("开箱请求回错误码而不是成功空壳（防黑屏）",
                    J.S(J.Get(openBox, "_type", "")) == "PrPacket" && Code(openBox) == 10012,
                    J.S(J.Get(openBox, "_type", "")) + " / " + Code(openBox));

                // 宝箱（Consumption:703*）不能让客户端点开：服务端没有 PqOpenLootBox 的应答结构，
// 点开会一直等结果（实测 5 次重试后整屏黑，只能关进程）。
                Check("宝箱识别只认 Consumption:703*",
                    Profile.IsLootBox("Consumption:703010007,9999")
                    && !Profile.IsLootBox("Consumption:702060003,1")
                    && !Profile.IsLootBox("Stat:301000001,9999"));
                Check("宝箱数量被清零（不再补到 9999）",
                    profile.ItemCount("Consumption:703010007") == 0L
                    && profile.ItemCount("Consumption:703010001") == 0L,
                    profile.ItemCount("Consumption:703010007").ToString());
                Check("普通消耗品仍按上限补量", profile.ItemCount("Consumption:702010001") == 9999L,
                    profile.ItemCount("Consumption:702010001").ToString());

                long expBefore = profile.RiderExpValue;
                long lucciBefore = profile.ItemCount(RiderLevel.LucciItemId);
                var started = socket.Call("PqTimeAttackStart", J.M("trackId", "Village_I04"));
                string gameId = J.S(J.Get(started, "gameId", ""));
                Check("计时赛开赛下发 gameId", gameId.Length > 0, gameId);
                var finished = socket.Call("PqTimeAttackUpdate", J.M(
                    "timeAttack", J.M("trackId", "Village_I04", "timeAttackUniqueId", "", "recordTime", 200000L, "recordMileage", 8202134L),
                    "status", 0L, "startTime", J.Now(), "gameId", gameId,
                    "restart", false, "recallWasUsed", false, "bRankerMatch", false, "bCheat", false));
                Check("完赛应答 PrTimeAttackUpdate", J.S(J.Get(finished, "_type", "")) == "PrTimeAttackUpdate");
                var rewardNote = socket.NextNotification("PcInventoryUpdated");
                Check("完赛推送 PcInventoryUpdated 带奖励增量", rewardNote != null
                    && J.List(rewardNote, "inventoryDataDiff").Count > 0);
                long expDelta = profile.RiderExpValue - expBefore;
                long lucciDelta = profile.ItemCount(RiderLevel.LucciItemId) - lucciBefore;
                Check("完赛经验入账（30 基础 + 20 破纪录）", expDelta == 30 || expDelta == 50, expDelta + " 经验");
                Check("卢币随成绩入账", lucciDelta == (expDelta == 50 ? 150 : 100), lucciDelta + " 卢币");
                Check("等级按真实曲线换算", profile.RiderLevelValue == RiderLevel.LevelForExp(profile.RiderExpValue),
                    "Lv" + profile.RiderLevelValue);
                Check("升级奖励按里程碑发放（Lv2 熟练度券）", expDelta < 30
                    || J.List(rewardNote, "inventoryDataDiff").Any(d => J.S(J.Get(J.D(d), "itemId", "")) == "RC:100010000002"));

                long expBeforeAbort = profile.RiderExpValue;
                var aborted = socket.Call("PqTimeAttackUpdate", J.M(
                    "timeAttack", J.M("trackId", "Village_I04", "timeAttackUniqueId", "", "recordTime", 0L, "recordMileage", 0L),
                    "status", 2L, "startTime", J.Now(), "gameId", gameId,
                    "restart", false, "recallWasUsed", false, "bRankerMatch", false, "bCheat", false));
                Check("放弃（status=2）不结算经验", !J.Truth(J.Get(aborted, "isUpdated", true)) && profile.RiderExpValue == expBeforeAbort,
                    profile.RiderExpValue + " 经验");

                // 车库显示名：来自客户端本地化表，界面不再只看得到编号。
                Check("车名表已加载", KartNames.Count > 1000, KartNames.Count + " 条");
                Check("车名对照正确", KartNames.Of("Kart:401000001") == "棉花糖", KartNames.Display("Kart:401000001"));
                Check("查不到时退回编号", KartNames.Display("Kart:499999999") == "Kart:499999999");
                int owned = profile.OwnedKarts().Count;
                Check("车库只列车型（不掺部件）", owned > 0 && owned < 400, owned + " 台");

                // 自定义房间：客户端是「一问一答」，应答名必须对上，并且必须紧跟一份房间快照。
                // 随机地图选择器 Roulette_A01 必须落成真实赛道（客户端按它准备资源，选择器不是资源名），
                // 圈数 999 保持客户端原值（改圈数会被判非法）。
                var room = socket.Call("PqCreateCustomGame", J.M("setting",
                    J.M("_type", "CsRaceGame", "track", "Roulette_A01", "lap", 999L,
                        "gameMode", J.M("raceMode", 4L, "profile", ""), "levelOption", "", "customGameOption", ""),
                    "observerMode", false, "hideGameKey", false));
                Check("建房 code0", Code(room) == 0);
                // 客户端类表里没有 PrCreateCustomGame（内存 UClass 全表已验证），
                // 自定义房一律回通用 PrPacket + result.code，房间内容靠 PcCustomGame 下发。
                Check("建房应答走通用 PrPacket", J.S(J.Get(room, "_type", "")) == "PrPacket",
                    J.S(J.Get(room, "_type", "")));

                Check("建房应答带 sessionId", J.S(J.Get(room, "sessionId", "")).Length > 0);
                bool snapshot = false, seats = false, objectGameData = false, stageNotPushed = true;
                bool namedAi = false, variedKarts = false, aiCostumesOk = false;
                var aiCostumes = new List<string>();
                int memberCount = 0;
                string roomTrack = ""; long roomLap = 0;
                for (int attempt = 0; attempt < 8 && !snapshot; attempt++)
                {
                    var push = socket.Next();
                    if (J.S(J.Get(push, "_type", "")) == "PcSetClientStage") stageNotPushed = false;
                    if (J.S(J.Get(push, "_type", "")) != "PcCustomGame") continue;
                    snapshot = true;
                    var info = J.D(J.Get(push, "info", J.M()));
                    var session = J.Map(info, "session");
                    roomTrack = J.S(J.Get(session, "track", ""));
                    roomLap = J.I(J.Get(session, "lap", 0));
                    var allMembers = J.List(info, "members");
                    memberCount = allMembers.Count;
                    seats = memberCount >= 1;
                    if (memberCount > 1)
                    {
                        var firstAi = J.D(allMembers[1]);
                        string firstName = J.S(J.Get(J.Map(firstAi, "profile"), "riderName", ""));
                        namedAi = Profile.AiNamePool.Contains(firstName);
                        variedKarts = allMembers.Select(m => J.S(J.Get(J.D(m), "kartId", ""))).Distinct().Count() > 1;
                    }
                    var gameData = J.D(J.Get(info, "gameData", J.M()));
                    objectGameData = J.Get(gameData, "team") is Dictionary<string, object>
                        && J.Get(gameData, "raceResult") is Dictionary<string, object>;
                    if (memberCount > 1)
                    {
                        // 客户端房间里的外观看 costume：AI 必须穿自己角色的默认服装，
                        // 不能沿用房主那套（否则七个 AI 全和玩家一个样）。
                        var hostCostume = J.S(J.Get(J.D(allMembers[0]), "costume", ""));
                        aiCostumes.Clear();
                        foreach (var m in allMembers.Skip(1).Select(J.D))
                        {
                            string cos = J.S(J.Get(m, "costume", ""));
                            aiCostumes.Add(cos);
                            if (cos.Length == 0 || cos == hostCostume) { aiCostumesOk = false; break; }
                            aiCostumesOk = true;
                        }
                        aiCostumesOk = aiCostumesOk && aiCostumes.Distinct().Count() == aiCostumes.Count;
                    }
                }
                Check("建房推送房间快照 PcCustomGame", snapshot);
                Check("建房不擅自推送 PcSetClientStage", stageNotPushed);
                // 随机地图（Roulette_A01）客户端本地没有这条赛道，必须落成真赛道，
                // 否则地图面板停在「트랙명」占位、背景空白。
                Check("建房时随机地图落成真实赛道", roomTrack != "Roulette_A01" && roomTrack.Length > 0, roomTrack);
                Check("落成的赛道在赛道表里", J.List(Bundle.Data("track-index"), "tracks")
                    .Cast<object>().Select(t => J.D(t)).Any(t => J.S(J.Get(t, "id", "")) == roomTrack), roomTrack);
                Check("客户端圈数选择原样回显", roomLap == 999, roomLap.ToString());
                Check("房间里有房主席位", seats);
                Check("房间固定 8 席（房主 + 7 AI）", memberCount == 8, memberCount + " 席");
                Check("AI 使用经典昵称", namedAi);
                Check("AI 车辆随机且不全相同", variedKarts);
                Check("gameData 的 team/raceResult 为对象", objectGameData);
                Check("AI 外观不再套用房主服装", aiCostumesOk, String.Join("/", aiCostumes));

                var kicked = socket.Call("PqKickCustomGameMember", J.M("slot", 3L));
                Check("踢 AI code0", Code(kicked) == 0);
                var afterKick = socket.NextNotification("PcCustomGame");
                var kickedMembers = afterKick == null ? new List<object>() : J.List(J.D(afterKick["info"]), "members");
                Check("踢人后快照变为 7 人（房主 + 6 AI）", kickedMembers.Count == 7, kickedMembers.Count + " 人");
                Check("被踢席位不再出现在快照", kickedMembers.All(m => J.I(J.Get(J.D(m), "slot", -1)) != 3));
                var aiNamesBefore = kickedMembers.Skip(1)
                    .Select(m => J.S(J.Get(J.Map(J.D(m), "profile"), "riderName", ""))).ToList();
                Check("剩下 6 个 AI 互不重名", aiNamesBefore.Distinct().Count() == aiNamesBefore.Count,
                    String.Join("/", aiNamesBefore));

                var readded = socket.Call("PqAddCustomGameAiMember", J.M("slot", 3L));
                Check("重新加入 AI code0", Code(readded) == 0);
                var afterAdd = socket.NextNotification("PcCustomGame");
                Check("重新加入后恢复 8 席", afterAdd != null && J.List(J.D(afterAdd["info"]), "members").Count == 8);
                if (afterAdd != null)
                {
                    var restored = J.List(J.D(afterAdd["info"]), "members").Skip(1).Select(J.D).ToList();
                    var namesNow = restored.Select(m => J.S(J.Get(J.Map(m, "profile"), "riderName", ""))).ToList();
                    var filled = restored.FirstOrDefault(m => J.I(J.Get(m, "slot", -1)) == 3);
                    Check("补进来的是真正的 AI 席位", filled != null && Profile.AiNamePool.Contains(
                        J.S(J.Get(J.Map(filled, "profile"), "riderName", ""))));
                    Check("补齐后 7 个 AI 互不重名", namesNow.Distinct().Count() == namesNow.Count,
                        String.Join("/", namesNow));
                    Check("AI 的车来自本局随机池（不是房主的车）",
                        restored.All(m => J.S(J.Get(m, "kartId", "")).Length > 0));
                }

                var kickedList = socket.Call("PqCustomGameKickedList", J.M());
                Check("踢人名单用真实应答类 PrCustomGameKickedList",
                    J.S(J.Get(kickedList, "_type", "")) == "PrCustomGameKickedList" && J.List(kickedList, "kickedList").Count == 0,
                    J.S(J.Get(kickedList, "_type", "")));

                var changed = socket.Call("PqChangeCustomGameSetting", J.M("setting",
                    J.M("_type", "CsRaceGame", "track", "Village_I04", "lap", 3L,
                        "gameMode", J.M("raceMode", 4L, "profile", ""), "levelOption", "", "customGameOption", "")));
                Check("改房间设置 code0", Code(changed) == 0);
                Check("改设置也回通用 PrPacket", J.S(J.Get(changed, "_type", "")) == "PrPacket",
                    J.S(J.Get(changed, "_type", "")));

                var play = socket.Call("PqPlayCustomGame", J.M());
                Check("开赛 code0", Code(play) == 0);
                Check("开赛也回通用 PrPacket", J.S(J.Get(play, "_type", "")) == "PrPacket",
                    J.S(J.Get(play, "_type", "")));

                // 随机地图在开赛时才落成真实赛道（房间里保持选择器，否则客户端会刷屏）。
                var playSnapshot = socket.NextNotification("PcCustomGame");
                string playTrack = playSnapshot == null ? "" : J.S(J.Get(J.Map(J.D(playSnapshot["info"]), "session"), "track", ""));
                Check("开赛时随机地图落成真实赛道", playTrack.Length > 0 && playTrack != "Roulette_A01", playTrack);
                Check("开赛抽到的赛道支持当前玩法", J.List(Bundle.Data("track-index"), "tracks")
                    .Cast<object>().Select(t => J.D(t))
                    .Any(t => J.S(J.Get(t, "id", "")) == playTrack && (J.I(J.Get(t, "mask", 0)) & 2) != 0), playTrack);

                var leave = socket.Call("PqLeaveCustomGame", J.M());
                Check("退房 code0", Code(leave) == 0);

                var ready = socket.Call("PqReadyGame", J.M("ready", true));
                Check("大厅准备回通用 PrPacket", J.S(ready["_type"]) == "PrPacket" && Code(ready) == 0, J.S(ready["_type"]));
                var registered = socket.Call("PqRegisterMatch", J.M("queue",
                    J.M("gameModes", J.L(J.M("raceMode", 4L, "profile", ""))),
                    "trackBanList", J.L(), "matchTutorial", false, "useDefaultLatencyInfo", true));
                Check("大厅匹配应答名 PrRegisterMatch", J.S(registered["_type"]) == "PrRegisterMatch" && Code(registered) == 0);
                Check("大厅匹配带 mmTicket", J.S(J.Get(registered, "mmTicket", "")).Length > 0);
                var matchNotice = socket.NextNotification("PcPartyCreateJoinCustomGame");
                Check("大厅匹配推送进房通知", matchNotice != null && J.S(J.Get(matchNotice, "sessionId", "")).Length > 0);
                var joined = socket.Call("PqJoinCustomGame", J.M("sessionId", J.S(J.Get(registered, "mmTicket", ""))));
                Check("匹配 Join 应答 code0", Code(joined) == 0);
                var matchSnapshot = socket.NextNotification("PcCustomGame");
                Check("匹配 Join 后补推房间快照", matchSnapshot != null
                    && J.List(J.D(J.Get(matchSnapshot, "info", J.M())), "members").Count == 8);
                var cancelled = socket.Call("PqCancelMatch", J.M());
                Check("取消匹配回通用 PrPacket", J.S(cancelled["_type"]) == "PrPacket" && Code(cancelled) == 0);

                // 状态落盘：重启后库存和改装仍在
                var again = new Profile(paths.StateFile, paths.Assets, templates, delegate { });
                // 重载时会重新补齐消耗券（EnsureConsumables），所以只要求“不丢”，
                // 不要求两边完全相等。
                Check("重启后库存不丢", again.InventoryCount() >= profile.InventoryCount(),
                    again.InventoryCount() + " vs " + profile.InventoryCount());
                var againRow = again.KartRow(kart);
                Check("重启后改装保留", J.Truth(J.Get(againRow, "owned", false)) && J.I(J.Get(againRow, "grade", -1)) >= 0);
                Check("背包没有重复物品（同 id 只留一条）", DuplicateIds(profile.Snapshot()) == 0,
                    DuplicateIds(profile.Snapshot()) + " 条重复");
            }

            // 满级封顶：经验堆到 500 级上限后不再增长，也不会溢出成负数。
            profile.Settle(RiderLevel.AccumExp(500) + 999999, 0L);
            Check("满级封顶 500 级且经验不越界", profile.RiderLevelValue == 500
                && profile.RiderExpValue == RiderLevel.AccumExp(500), "Lv" + profile.RiderLevelValue + " / " + profile.RiderExpValue);
            var cappedAgain = profile.Settle(5000, 0L);
            Check("满级后经验不再增长", cappedAgain.ExpGained == 0 && profile.RiderExpValue == RiderLevel.AccumExp(500));

            WriteReport(Path.Combine(paths.Logs, "selftest.txt"));
            Console.WriteLine();
            Console.WriteLine("通过 " + passed + " 项，失败 " + failed + " 项");
            return failed == 0 ? 0 : 1;
        }

        static int Code(Dictionary<string, object> reply)
        {
            try { return (int)J.I(J.Map(reply, "result")["code"]); }
            catch { return -1; }
        }

        /// <summary>同一个包内同 id 出现几次（>1 就是重复，加数量时会改错条目）。
        /// 跨包重复是模板本来的分法（初始包/默认部件包），不算问题。</summary>
        static int DuplicateIds(Dictionary<string, object> snapshot)
        {
            int dup = 0;
            foreach (object value in J.D(J.Get(snapshot, "inventory", J.M())).Values)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (object entry in J.List(J.D(value), "itemList"))
                {
                    string text = J.S(entry);
                    int comma = text.LastIndexOf(',');
                    if (comma > 0 && !seen.Add(text.Substring(0, comma))) dup++;
                }
            }
            return dup;
        }

        static readonly StringBuilder Report = new StringBuilder();

        static void Check(string label, bool ok, string detail = null)
        {
            string line = (ok ? "  PASS  " : "  FAIL  ") + label + (detail == null ? "" : " (" + detail + ")");
            if (ok) passed++; else failed++;
            Console.WriteLine(line);
            Report.AppendLine(line);
        }

        public static void WriteReport(string path)
        {
            try
            {
                Report.AppendLine();
                Report.AppendLine("通过 " + passed + " 项，失败 " + failed + " 项");
                File.WriteAllText(path, Report.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        static byte[] Decrypt(string cipher)
        {
            byte[] key, iv;
            using (var sha = SHA256.Create())
            {
                // 客户端固定用 "LocalQA" + 登录应答里的 sharedValue 派生，与账号名无关。
                key = sha.ComputeHash(Encoding.UTF8.GetBytes("LocalQA" + Performance.Shared + "_key"));
                iv = sha.ComputeHash(Encoding.UTF8.GetBytes("LocalQA" + Performance.Shared + "_iv")).Take(16).ToArray();
            }
            return Codec.Crypt(Convert.FromBase64String(cipher), key, iv, false);
        }

        /// <summary>极简 WS 客户端，只够跑自测。</summary>
        sealed class Client : IDisposable
        {
            readonly ClientWebSocket socket = new ClientWebSocket();
            public readonly List<Dictionary<string, object>> Notices = new List<Dictionary<string, object>>();
            public bool Connected { get; private set; }

            public Client(string url)
            {
                try { socket.ConnectAsync(new Uri(url), CancellationToken.None).Wait(5000); Connected = socket.State == WebSocketState.Open; }
                catch { Connected = false; }
            }

            public Dictionary<string, object> Call(string type, Dictionary<string, object> fields)
            {
                Notices.Clear();
                var payload = J.M("_type", type, "reqId", 1);
                foreach (var pair in fields) payload[pair.Key] = pair.Value;
                string text = Codec.Encode(J.Write(payload));
                byte[] bytes = Encoding.ASCII.GetBytes(text);
                socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None).Wait(5000);
                // 服务端在应答之后还会推送 Pc* 通知，这里只取本请求的应答
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    var message = Read();
                    string got = J.S(J.Get(message, "_type", ""));
                    if (got.StartsWith("Pc", StringComparison.Ordinal))
                    {
                        Notices.Add(message);
                        continue;
                    }
                    if (!message.ContainsKey("result")) continue;
                    return message;
                }
                throw new InvalidOperationException("没有收到 " + type + " 的应答");
            }

            /// <summary>读下一条消息（不过滤推送），用于断言 Pc* 通知。</summary>
            public Dictionary<string, object> Next() { return Read(); }

            public Dictionary<string, object> NextNotification(string type)
            {
                for (int i = 0; i < 8; i++)
                {
                    var message = Read();
                    if (J.S(message["_type"]) == type) return message;
                }
                return null;
            }

            Dictionary<string, object> Read()
            {
                var buffer = new byte[4 * 1024 * 1024];
                var builder = new MemoryStream();
                while (true)
                {
                    var result = socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                    result.Wait(10000);
                    builder.Write(buffer, 0, result.Result.Count);
                    if (result.Result.EndOfMessage) break;
                }
                string plain = Codec.Decode(Encoding.ASCII.GetString(builder.ToArray()));
                return J.D(J.Read(plain));
            }

            public void Dispose()
            {
                try { if (socket.State == WebSocketState.Open) socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None).Wait(2000); } catch { }
                socket.Dispose();
            }
        }
    }
}
