using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Rebirth
{
    /// <summary>
    /// 玩家本地存档 + 请求处理。全部状态放在 data/state.json（可直接编辑/备份）。
    /// 车辆解锁、改装、升级都在这里落地：客户端发来的请求先经过这里，再回给客户端。
    /// </summary>
    sealed class Profile
    {
        static readonly string[] LoginFields = ("itemPresetOn itemEquipmentOn itemPresetSlotVector ownKartsUpgradeInfo optionSetting licenseData " +
            "tutorialData liveryVector liveryStickerVector emblemItemIdOn customProperties crossPlayEnabled autoReady quickMatchData " +
            "ownCostumeAttrInfo rankMatchTierData balloon riderName").Split(' ');

        static readonly string[] VehicleSlots = "PartBack PartFront PartSide PartHandle PartPlate PartWheel KartAura KartBooster SkidMark".Split(' ');
        static readonly string[] AiRiderNames = { "皮蛋", "宝宝", "小强", "黑妞", "胖墩", "葱头", "蓝蓝", "布罗迪" };
        public static readonly IReadOnlyList<string> AiNamePool = AiRiderNames;
        static string lastRoomLogType;
        static int lastRoomLogCount;

        public const int MaxAssetBytes = 64 * 1024 * 1024;

        public readonly string StatePath;
        public readonly string AssetDirectory;
        public Performance Performance;
        public readonly Dictionary<string, object> GearRules = J.Map(Bundle.Data("local-gear-rules"), "rules");
        // 四项核心性能齿轮（加速器加速/漂移加速/加速器时间/加速器充能量）和别的齿轮一样可调：
        // 出厂默认 0（由数据源 defaults 决定），玩家自己加点，重置按钮也必须能把它们清零。
        // 早期把它们误当“锁定项”写成 tunable:false + Janitor 强制回写 defaults，
        // 后果就是一安装就被打回 0、重置按钮清不掉——这与原版逻辑相反。
        readonly Dictionary<string, object> limits = Bundle.Data("local-vehicle-gear-limits");
        readonly Dictionary<string, object> costumes = Bundle.Data("local-costume-rules");
        readonly Dictionary<string, object> upgradeRules = Bundle.Data("local-upgrade-rules");
        readonly Dictionary<string, object> upgradeVehicles = Bundle.Data("local-upgrade-vehicles");
        readonly Dictionary<string, object> balloonRules = J.Map(Bundle.Data("local-balloon-rules"), "definition");
        readonly List<object> tracks = J.List(Bundle.Data("local-tracks"), "tracks");
        readonly Action<string> log;
        readonly Dictionary<string, object> rankIdentity;
        readonly Dictionary<string, object> baseProfile;
        readonly string riderName;
        readonly RoomService room = new RoomService();
        readonly Random roomDice = new Random(Guid.NewGuid().GetHashCode());
        readonly HashSet<string> unknownGears = new HashSet<string>();
        Dictionary<string, object> state;

        public Profile(string statePath, string assetDir, Dictionary<string, object> templates, Action<string> logger)
            : this(statePath, assetDir, templates, logger, null, false) { }

        /// <summary>
        /// riderName：新档要用的玩家名（首次进游戏让玩家自己输入的那个）。
        /// fresh：当作全新玩家开档——旧存档先备份到旁边，再按“什么都没升过”重建。
        /// </summary>
        public Profile(string statePath, string assetDir, Dictionary<string, object> templates, Action<string> logger, string riderName, bool fresh)
        {
            StatePath = statePath;
            AssetDirectory = assetDir;
            this.riderName = (riderName ?? "").Trim();
            log = logger ?? delegate { };
            Directory.CreateDirectory(Path.GetDirectoryName(statePath));
            Directory.CreateDirectory(assetDir);
            var loginTemplate = J.D(J.Read(J.S(templates["PqLogin"])));
            rankIdentity = J.M("accountId", loginTemplate["accountId"],
                "country", J.Get(J.Map(loginTemplate, "profile"), "countryCode", ""),
                "platform", J.Get(J.Map(loginTemplate, "profile"), "platform", 0));
            baseProfile = J.D(J.Copy(J.Get(loginTemplate, "profile", J.M())));
            // 「新玩家开档」：先把旧存档挪到旁边留证据，再按空档重建，绝不直接删。
            if (fresh && File.Exists(statePath))
            {
                string backup = statePath + ".old-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                try { File.Move(statePath, backup); log("旧存档已备份：" + Path.GetFileName(backup)); }
                catch (Exception e) { log("旧存档备份失败，改为直接重建：" + e.Message); try { File.Delete(statePath); } catch { } }
            }
            if (File.Exists(statePath))
            {
                try { state = J.D(J.Read(File.ReadAllText(statePath, Encoding.UTF8))); }
                catch (Exception e) { log("存档损坏，改用模板重建：" + e.Message); state = null; }
            }
            if (state == null) { state = Seed(templates); if (fresh) Fresh(state); Save(); }
            else Migrate(templates);
        }

        // ---------- 建档 / 迁移 ----------
        Dictionary<string, object> Seed(Dictionary<string, object> templates)
        {
            var login = J.D(J.Read(J.S(templates["PqLogin"])));
            var seed = J.M();
            foreach (string key in LoginFields) if (login.ContainsKey(key)) seed[key] = J.Copy(login[key]);
            J.EnsureMap(seed, "ownCostumeAttrInfo");

            var inventory = J.D(J.Read(J.S(templates["PqInventory"])));
            seed["inventory"] = inventory.Where(p => p.Key.StartsWith("inventoryData", StringComparison.Ordinal))
                                          .ToDictionary(p => p.Key, p => J.Copy(p.Value));
            seed["records"] = J.D(J.Read(J.S(templates["PqTimeAttackGetRecords"])))["records"];
            var presets = J.D(J.Read(J.S(templates["PqCustomPresetList"])));
            seed["customPresets"] = J.M("kartPreset", presets["kartPreset"], "charPreset", presets["charPreset"]);
            // 新档一律留空：名字交给客户端在进大厅前的起名界面里填（含查重），
            // 填完由 PqSetRiderName 写进存档，之后一直用它。
            seed["riderName"] = riderName;
            Janitor(seed);
            return seed;
        }

        /// <summary>
        /// 补足消耗类道具（熟练度券、属性强化券）。
        ///
        /// 模板 PqInventory 里这些券的数量全是 1，商城又已经停了，新档就变成
        /// “升级界面有券但只有一张”，用完就卡住。清单来自一份真实的满配存档，
        /// 这里统一补到 9999。只补不删：玩家背包里其它东西一律不动。
        /// </summary>
        bool EnsureConsumables(Dictionary<string, object> target)
        {
            var doc = Bundle.Data("local-consumables");
            long count = J.I(J.Get(doc, "count", 9999L));
            var inventory = J.EnsureMap(target, "inventory");
            bool changed = false;
            foreach (var pair in J.Map(doc, "bags"))
            {
                var bag = J.EnsureMap(inventory, pair.Key);
                var list = J.EnsureList(bag, "itemList");
                var at = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < list.Count; i++)
                {
                    string text = J.S(list[i]);
                    int comma = text.LastIndexOf(',');
                    if (comma > 0) at[text.Substring(0, comma)] = i;
                }
                foreach (var idValue in J.A(pair.Value))
                {
                    string id = J.S(idValue);
                    if (id.Length == 0) continue;
                    // 宝箱（Consumption:703*）不补量：服务端没有开箱流程，给了 9999 个点开就是黑屏。
                    if (IsLootBox(id)) continue;
                    string wanted = id + "," + count.ToString(CultureInfo.InvariantCulture);
                    int index;
                    if (at.TryGetValue(id, out index))
                    {
                        if (J.S(list[index]) == wanted) continue;
                        list[index] = wanted;
                    }
                    else list.Add(wanted);
                    changed = true;
                }
            }
            if (changed) log("消耗券已补足：熟练度券 / 属性券 ×" + count);
            return changed;
        }

        /// <summary>
        /// 全新玩家档：成绩清空、每台车回到原厂（等级 1 / 经验 0 / 熟练度 0 / 齿轮全 0）。
        ///
        /// 只清“进度”，不清“持有”：车、道具、人物照旧都在——这是本启动器“解锁全部内容”的定位，
        /// 玩家一进来就有车可开，但没有任何一台是改装过的，也没有任何一条成绩。
        /// 齿轮点数（totalGearCount）保留原厂额度，所以改装界面能用，只是分配全为 0。
        /// </summary>
        void Fresh(Dictionary<string, object> target)
        {
            target["records"] = J.M();
            target["rankVersion"] = 1L;
            target["balloon"] = J.M();
            // 车手等级也回到 1 级 0 经验，已领的升级奖励清空（否则新档一进游戏就少一批里程碑）。
            target["riderLevel"] = 1L;
            target["riderExp"] = 0L;
            target["riderLevelClaimed"] = J.L();
            // 新档卢币给起始值，而不是模板里的 2147483647（那样奖励永远加不进去）。
            SetItemCount(target, RiderLevel.LucciItemId, RiderLevel.LucciStart);
            SetItemCount(target, RiderLevel.KcoinItemId, RiderLevel.KcoinStart);
            SetItemCount(target, RiderLevel.MileageItemId, RiderLevel.MileageStart);
            target["lucciNormalized"] = true;
            target["currencyNormalized"] = true;
            target.Remove("activeRace");
            target.Remove("recordUpgrades");
            target.Remove("legacyOverBudget");
            EnsureConsumables(target);
            // 新档同样要全解锁（Migrate 那条只在旧存档上跑，新档走这里）。
            target["allItemsUnlocked"] = true;
            log("全解锁：背包补进 " + UnlockEverything(target) + " 件（含全部标志 Stat 与贴纸 Sticker）");
            int karts = 0;
            foreach (var pair in J.Map(target, "ownKartsUpgradeInfo"))
            {
                var upgrade = J.D(pair.Value);
                // -1 是客户端模板里的“未升级”哨兵；0 已经代表 Common 等级，
                // 重置后若写 0，界面会误以为车辆已经升过级。
                upgrade["grade"] = -1L;
                upgrade["level"] = 1L;
                upgrade["expPoint"] = 0L;
                upgrade["skillPoint"] = 0L;
                upgrade["engineType"] = 0L;
                var info = J.EnsureMap(upgrade, "gearInfo");
                var settings = J.EnsureMap(info, "gearSettings");
                foreach (string key in settings.Keys.ToList()) settings[key] = 0L;
                info["hadReset"] = 0L;
                info["remainGearCount"] = J.Get(info, "totalGearCount", 0L);
                karts++;
            }
            log("新档已建立：玩家「" + J.S(J.Get(target, "riderName", "")) + "」，" + karts + " 台车回到原厂，成绩已清空");
        }

        void Migrate(Dictionary<string, object> templates)
        {
            bool dirty = false;
            var seed = Seed(templates);
            foreach (string key in LoginFields) if (!state.ContainsKey(key) && seed.ContainsKey(key)) { state[key] = J.Copy(seed[key]); dirty = true; }
            if (!state.ContainsKey("inventory")) { state["inventory"] = seed["inventory"]; dirty = true; }
            // 模板里新出现的物品一律补进库存 —— 这就是“解锁全部车辆/道具”的落点。
            // 注意按「物品 id」判重，不能按「id,数量」整串判重：等级奖励会把卢币数量改成 50000 之类，
            // 整串一比就对不上，重启后模板里的 2147483647 又会被加回来，同一件物品在背包里出现两条。
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (object value in J.D(state["inventory"]).Values)
                foreach (object entry in J.List(J.D(value), "itemList"))
                {
                    string text = J.S(entry);
                    int comma = text.LastIndexOf(',');
                    present.Add(comma > 0 ? text.Substring(0, comma) : text);
                }
            foreach (var pair in J.D(seed["inventory"]))
            {
                var target = J.EnsureMap(J.D(state["inventory"]), pair.Key);
                foreach (var entry in J.List(J.D(pair.Value), "itemList"))
                {
                    string text = J.S(entry);
                    int comma = text.LastIndexOf(',');
                    if (!present.Add(comma > 0 ? text.Substring(0, comma) : text)) continue;
                    J.List(target, "itemList").Add(text);
                    dirty = true;
                }
            }
            if (!state.ContainsKey("records")) { state["records"] = J.M(); dirty = true; }
            if (!state.ContainsKey("customPresets")) { state["customPresets"] = seed["customPresets"]; dirty = true; }
            if (EnsureRider()) dirty = true;
            // 卢币一次性规范化：登录模板把它写成 2147483647（“解锁全量”的副作用），
            // 那样任何奖励都加不进去。玩家已同意改成可增长的起始值，只做一次。
            if (!state.ContainsKey("lucciNormalized"))
            {
                SetItemCount(state, RiderLevel.LucciItemId, RiderLevel.LucciStart);
                state["lucciNormalized"] = true;
                dirty = true;
                log("卢币规范化：" + RiderLevel.LucciItemId + " → " + RiderLevel.LucciStart + "（原值 2147483647 加不进任何奖励）");
            }
            // K 币/里程被登录模板顶成了 2147483647，同理：界面上是一串没法读的天文数字，
            // 并且任何加减都溢出。一次性换成可读、可增长的起始值。
            if (!state.ContainsKey("currencyNormalized"))
            {
                SetItemCount(state, RiderLevel.KcoinItemId, RiderLevel.KcoinStart);
                SetItemCount(state, RiderLevel.MileageItemId, RiderLevel.MileageStart);
                state["currencyNormalized"] = true;
                dirty = true;
                log("K 币/里程规范化：" + RiderLevel.KcoinItemId + " → " + RiderLevel.KcoinStart + "，" + RiderLevel.MileageItemId + " → " + RiderLevel.MileageStart);
            }
            if (EnsureConsumables(state)) dirty = true;
            // 宝箱一次性归 0：以前的版本把 Consumption:703* 也顶到了 9999，
            // 而服务端没有开箱（PqOpenLootBox）的应答结构，客户端点开会一直等结果 → 黑屏。
            if (!state.ContainsKey("lootBoxesCleared"))
            {
                int boxes = 0;
                foreach (var bag in J.Map(state, "inventory"))
                {
                    var list = J.List(J.D(bag.Value), "itemList");
                    for (int i = 0; i < list.Count; i++)
                    {
                        string text = J.S(list[i]);
                        if (!IsLootBox(text)) continue;
                        int comma = text.LastIndexOf(',');
                        if (comma < 1) continue;
                        list[i] = text.Substring(0, comma) + ",0";
                        boxes++;
                    }
                }
                state["lootBoxesCleared"] = true;
                dirty = true;
                log("宝箱归 0：" + boxes + " 种（Consumption:703*，服务端没有开箱流程，点开会黑屏）");
            }
            // 全解锁（一次性）：把物品表里所有可持有物品都补进背包——车辆、人物、服装、
            // 动作、表情、贴纸，以及「标志」Stat:602xxxxxx。以前只下发了登录模板里的那一部分，
            // 所以简介页的标志只亮几个、贴纸列表几乎空白。
            if (!state.ContainsKey("allItemsUnlocked"))
            {
                int added = UnlockEverything(state);
                state["allItemsUnlocked"] = true;
                dirty = true;
                log("全解锁：背包补进 " + added + " 件（含全部标志 Stat 与贴纸 Sticker）");
            }
            if (Janitor(state)) dirty = true;
            if (dirty) { Save(); log("存档已升级：补齐 " + InventoryCount() + " 件物品"); }
        }

        /// <summary>
        /// 统一修正：把每台车的齿轮分配夹回该车允许的范围，并让“总齿轮/剩余”与分配值自洽。
        /// 客户端保存齿轮时按自己算出来的余额判断，余额和界面上的分配对不上就会直接拒绝保存，
        /// 所以这里必须让 totalGearCount - 已分配 = remainGearCount 恒成立。
        /// </summary>
        bool Janitor(Dictionary<string, object> target)
        {
            var sampledVehicles = J.Map(Bundle.Data("local-speed-bodies"), "vehicles");
            var vehicles = J.Map(limits, "vehicles");
            bool changed = false;
            foreach (var pair in J.Map(target, "ownKartsUpgradeInfo"))
            {
                object definition;
                bool known = vehicles.TryGetValue(pair.Key, out definition);
                var upgrade = J.D(pair.Value);
                string before = J.Write(upgrade);
                // 等级 -1 是"未升级"的内部标记，客户端拿它去查齿轮/改装表会查不到，
                // 表现就是改装界面里怎么调都不让保存。这里统一落到该车的初始等级。
                long grade = J.I(J.Get(upgrade, "grade", 0));
                if (grade < 0 || grade > 255)
                    upgrade["grade"] = J.I(J.Get(J.Map(upgradeVehicles, "baseGrades"), pair.Key, 0L));
                // 熟练度点数（skillPoint）是升级界面进度条的左端，缺这个键时客户端
                // 会当成“没有点数”，用券也升不上去。
                if (!upgrade.ContainsKey("skillPoint")) upgrade["skillPoint"] = 0L;

                var info = J.Map(upgrade, "gearInfo");
                var settings = J.Map(info, "gearSettings");

                // 注意：这里曾经按 defaults 强制回写四项性能齿轮，那是把「出厂值」当成了
                // 「永久锁定值」。结果是玩家一安装齿轮、下一次 Migrate 就被打回 0，
                // 而且重置按钮也清不掉——与原版行为完全相反。
                // 出厂 0 由 Fresh()（新档清零）+ local-vehicle-gear-limits.json 的 defaults 保证；
                // 老档里玩家自己加的点必须原样保留，Janitor 只负责夹到合法档位/预算。
                if (known && J.S(J.D(definition)["kartType"]) == "EKtKartType::Speed")
                {
                    var caps = J.Map(J.D(definition), "gearLimit");
                    var defaults = J.Map(J.D(definition), "defaults");
                    var vehicleDefaults = sampledVehicles.ContainsKey(pair.Key)
                        ? J.Map(J.Map(J.Map(J.Map(sampledVehicles, pair.Key), "upgrade"), "gearInfo"), "gearSettings")
                        : defaults;
                    foreach (var rule in GearRules)
                    {
                        bool tunable = J.B(J.D(rule.Value)["tunable"]);
                        long cap = J.I(J.Get(caps, rule.Key, 0));
                        long current = J.I(J.Get(settings, rule.Key, 0));
                        if (!tunable || J.I(J.Get(defaults, rule.Key, 0)) < 0)
                        {
                            // 锁定项＝车型出厂固值（gearLimit 与 defaults 相同，玩家本来改不了）。
                            // 必须以车型定义里的 defaults 为准；早期这里回填采样表，那是
                            // “某位玩家当时的档位”，不是原厂值，一旦采样带改装就会污染所有车。
                            object fixedValue;
                            if (defaults != null && defaults.TryGetValue(rule.Key, out fixedValue)) settings[rule.Key] = J.Copy(fixedValue);
                            else if (vehicleDefaults.ContainsKey(rule.Key)) settings[rule.Key] = J.Copy(vehicleDefaults[rule.Key]);
                            else settings[rule.Key] = 0L;
                            continue;
                        }
                        var allowed = J.List(J.Map(GearRules, rule.Key), "values").Select(J.I)
                                       .Where(v => cap <= 0 || v <= cap).ToList();
                        if (!allowed.Any(v => v == current))
                            settings[rule.Key] = allowed.Where(v => v <= current).DefaultIfEmpty(0L).Max();
                    }
                }

                string[] counted = settings.Keys.Where(k => GearRules.ContainsKey(k) && J.B(J.Map(GearRules, k)["tunable"]))
                                              .ToArray();
                long spent = counted.Sum(k => J.I(settings[k]));
                long total = J.I(J.Get(info, "totalGearCount", 51));
                if (total < spent)
                {
                    // 历史存档里分配超过预算（模板样本造成），按“从高到低削”回收，先保证能保存。
                    foreach (string key in counted.OrderByDescending(k => J.I(settings[k])))
                    {
                        if (spent <= total) break;
                        long drop = Math.Min(J.I(settings[key]), spent - total);
                        settings[key] = J.I(settings[key]) - drop;
                        spent -= drop;
                    }
                }
                info["totalGearCount"] = total;
                info["remainGearCount"] = total - spent;
                if (J.Write(upgrade) != before) changed = true;
            }
            if (changed) log("存档已归一：齿轮分配与余额对齐");
            if (DedupeInventory(target)) changed = true;
            return changed;
        }

        /// <summary>
        /// 同一件物品在背包里出现多条时只保留数量最大的那条。
        /// 老版本按「id,数量」整串判重，模板一升级就会把同一件物品再加一遍；
        /// 这种重复会让登录增量把同一件物品报两遍（数量还不一样），必须清掉。
        /// </summary>
        bool DedupeInventory(Dictionary<string, object> target)
        {
            var inventory = J.Get(target, "inventory") as Dictionary<string, object>;
            if (inventory == null) return false;
            bool changed = false;
            int removed = 0;
            foreach (object value in inventory.Values)
            {
                var bag = value as Dictionary<string, object>;
                if (bag == null) continue;
                var list = J.List(bag, "itemList");
                var best = new Dictionary<string, long>(StringComparer.Ordinal);
                foreach (object entry in list)
                {
                    string text = J.S(entry);
                    int comma = text.LastIndexOf(',');
                    if (comma < 1) continue;
                    string id = text.Substring(0, comma);
                    long count;
                    if (!long.TryParse(text.Substring(comma + 1), out count)) count = 0L;
                    long have;
                    if (!best.TryGetValue(id, out have) || count > have) best[id] = count;
                }
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    string text = J.S(list[i]);
                    int comma = text.LastIndexOf(',');
                    if (comma < 1) continue;
                    string id = text.Substring(0, comma);
                    long have;
                    if (!best.TryGetValue(id, out have)) { list.RemoveAt(i); removed++; changed = true; continue; }
                    string keep = id + "," + have.ToString(CultureInfo.InvariantCulture);
                    if (String.Equals(text, keep, StringComparison.Ordinal)) { best.Remove(id); continue; }
                    list.RemoveAt(i);
                    removed++;
                    changed = true;
                }
            }
            if (removed > 0) log("存档已归一：清掉 " + removed + " 条重复物品（同 id 只留数量最大的一条）");
            return changed;
        }

        // ---------- 存取 ----------
        public Dictionary<string, object> Snapshot() { return J.D(J.Copy(state)); }

        /// <summary>当前要跑的车：本场比赛记录里的车型优先，其次身上穿着的那台。</summary>
        public string RaceKart()
        {
            var race = J.Get(state, "activeRace") as Dictionary<string, object>;
            if (race != null)
            {
                var preset = J.Get(race, "itemPresetOn") as Dictionary<string, object>;
                var map = preset != null ? J.Get(preset, "itemMap") as Dictionary<string, object> : null;
                string kart = map != null ? J.S(J.Get(map, "Kart", "")) : "";
                if (kart.Length > 0) return kart;
            }
            var equipped = J.Get(J.Get(state, "itemPresetOn") as Dictionary<string, object> ?? J.M(), "itemMap") as Dictionary<string, object>;
            return equipped != null ? J.S(J.Get(equipped, "Kart", "")) : "";
        }

        /// <summary>该车当前的齿轮档位，车身参数要按它算增量。</summary>
        public Dictionary<string, object> RaceGears(string kart)
        {
            var empty = new Dictionary<string, object>();
            if (String.IsNullOrEmpty(kart)) return empty;
            var upgrades = J.Get(state, "ownKartsUpgradeInfo") as Dictionary<string, object>;
            object record;
            if (upgrades == null || !upgrades.TryGetValue(kart, out record)) return empty;
            var info = J.Get(J.D(record), "gearInfo") as Dictionary<string, object>;
            var gears = info != null ? J.Get(info, "gearSettings") as Dictionary<string, object> : null;
            return gears ?? empty;
        }

        public void Save()
        {
            string temp = StatePath + ".tmp";
            File.WriteAllText(temp, J.Write(state), new UTF8Encoding(false));
            if (File.Exists(StatePath)) File.Replace(temp, StatePath, null);
            else File.Move(temp, StatePath);
        }

        /// <summary>宝箱（Consumption:703*）：服务端没有开箱流程，客户端点开会一直等结果（黑屏）。</summary>
        internal static bool IsLootBox(string text)
        {
            if (String.IsNullOrEmpty(text)) return false;
            int comma = text.LastIndexOf(',');
            string id = comma > 0 ? text.Substring(0, comma) : text;
            return id.StartsWith("Consumption:703", StringComparison.Ordinal);
        }

        /// <summary>库存副本：消耗类（Stat/Cash）按上限给量，避免升级材料不够用。</summary>
        Dictionary<string, object> Stock()
        {
            var copy = J.D(J.Copy(state["inventory"]));
            foreach (var pair in copy)
            {
                var bag = pair.Value as Dictionary<string, object>;
                if (bag == null) continue;
                var list = J.List(bag, "itemList");
                for (int i = 0; i < list.Count; i++)
                {
                    string text = J.S(list[i]);
                    // 消耗品（Stat: 属性点 / Consumption: 各种券）统一按月上限给量，
                    // 客户端升级车/换属性时会先看背包里够不够，够了才放行。
                    if (!text.StartsWith("Stat:", StringComparison.Ordinal)
                        && !text.StartsWith("Consumption:", StringComparison.Ordinal)) continue;
                    // 宝箱不能补量：服务端没有开箱流程，客户端点开会一直等结果（黑屏）。
                    if (IsLootBox(text)) continue;
                    int comma = text.LastIndexOf(',');
                    if (comma < 1) continue;
                    list[i] = text.Substring(0, comma + 1) + "9999";
                }
            }
            return copy;
        }

        /// <summary>库存增量：客户端只接受 {itemId, itemDataBefore, itemDataAfter} 这种结构。</summary>
        List<object> InventoryDiff()
        {
            var diff = new List<object>();
            var seen = new HashSet<string>();
            foreach (var value in J.D(state["inventory"]).Values)
                foreach (var entry in J.List(J.D(value), "itemList"))
                {
                    string text = J.S(entry);
                    int comma = text.LastIndexOf(',');
                    string id = comma > 0 ? text.Substring(0, comma) : text;
                    if (id.Length == 0 || !seen.Add(id)) continue;
                    // 数量必须照库存里写的给：客户端只认这个增量包，
                    // 一律写 1 的话背包里所有消耗品（熟练度券、金币）都只剩 1 个。
                    long count = 1;
                    if (comma > 0) long.TryParse(text.Substring(comma + 1), out count);
                    if (count < 1) count = 1;
                    diff.Add(J.M("itemId", id,
                        "itemDataBefore", J.M("itemCount", 0),
                        "itemDataAfter", J.M("itemCount", count)));
                }
            return diff;
        }

        public int InventoryCount()        {
            var inventory = J.D(state["inventory"]);
            var unique = new HashSet<string>();
            foreach (var value in inventory.Values) foreach (var entry in J.List(J.D(value), "itemList")) unique.Add(J.S(entry));
            return unique.Count;
        }

        public List<string> OwnedKarts()
        {
            var result = new List<string>();
            var seen = new HashSet<string>();
            // 库存里 Kart:4 开头的条目绝大多数是部件（轮胎/车牌/加速器/车贴）。
            // 只认「车型定义表里存在」的那些，才是真正的车，否则列表会被上千件部件灌满。
            var vehicles = J.Map(limits, "vehicles");
            foreach (var value in J.D(state["inventory"]).Values)
                foreach (var entry in J.List(J.D(value), "itemList"))
                {
                    string text = J.S(entry);
                    if (!text.StartsWith("Kart:4", StringComparison.Ordinal)) continue;
                    string kart = text.Split(',')[0];
                    if (IsPartKart(kart)) continue;
                    if (vehicles.Count > 0 && !vehicles.ContainsKey(kart)) continue;
                    if (seen.Add(kart)) result.Add(kart);
                }
            result.Sort(StringComparer.Ordinal);
            return result;
        }

        static bool IsPartKart(string kart)
        {
            int colon = kart.IndexOf(':');
            if (colon < 0 || kart.Length < colon + 4) return true;
            string seg = kart.Substring(colon + 1, 3);
            return seg == "402" || seg == "403" || seg == "404" || seg == "405";
        }

        // ---------- 车库：等级 / 齿轮 ----------
        public List<object> GearValues(string kart, Dictionary<string, object> upgrade, string name)
        {
            var vehicles = J.Map(limits, "vehicles");
            if (!vehicles.ContainsKey(kart)) return J.L();
            var vehicle = J.D(vehicles[kart]);
            if (J.S(vehicle["kartType"]) != "EKtKartType::Speed") return null;
            var rule = J.Map(J.Map(limits, "rules"), name);
            long limit = J.I(J.Map(vehicle, "gearLimit")[name]);
            bool tunable = !GearRules.ContainsKey(name) || J.B(J.Map(GearRules, name)["tunable"]);
            if (J.I(J.Map(vehicle, "defaults")[name]) < 0 || !tunable || limit <= 0
                || !J.List(rule, "engineTypes").Any(v => J.Same(v, J.Get(upgrade, "engineType")))
                || J.S(rule["kartType"]) == "EKtKartType::Item") return J.L();
            J.Need(J.S(rule["unlockGrade"]) == "EKtItemGrade::Common", "竞速齿轮等级限制尚未解析");
            return J.List(J.Map(GearRules, name), "values").Where(v => J.B(rule["onoff"]) || J.I(v) <= limit).ToList();
        }

        /// <summary>GearValues 的宽容版：解析不到位时返回空表（= 不限制），而不是把整笔请求判非法。</summary>
        List<object> SafeValues(string kart, Dictionary<string, object> upgrade, string name)
        {
            try { return GearValues(kart, upgrade, name) ?? J.L(); }
            catch { return J.L(); }
        }

        /// <summary>
        /// 计时赛幽灵记录文件的位置：客户端自己会把每次成绩写进 profile\Saved\SaveGames\TimeAttackRecord\&lt;轨道&gt;_TimeAttack_v0.0.0.sav，
        /// 另外允许用户把喜欢的幽灵放进 data\trialtower 覆盖。只接受纯文件名，避免路径穿越。
        /// </summary>
        public string TrialTowerPath(string name)
        {
            if (String.IsNullOrEmpty(name)) return null;
            if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0 || name.IndexOf("..", StringComparison.Ordinal) >= 0) return null;
            string root = Path.GetDirectoryName(Path.GetDirectoryName(StatePath));
            foreach (string dir in new[]
            {
                Path.Combine(AssetDirectory, "..", "trialtower"),
                Path.Combine(root, @"profile\Saved\SaveGames\TimeAttackRecord"),
                Path.Combine(root, @"profile\Saved\SaveGames")
            })
            {
                string file = Path.Combine(dir, name);
                try { if (File.Exists(file)) return Path.GetFullPath(file); }
                catch { }
            }
            return null;
        }

        long Spent(string kart, Dictionary<string, object> upgrade, Dictionary<string, object> settings)
        {
            return settings.Where(p => GearRules.ContainsKey(p.Key) && J.B(J.Map(GearRules, p.Key)["tunable"])
                                      && SafeValues(kart, upgrade, p.Key).Count != 0)
                           .Sum(p => J.I(p.Value));
        }

        public Dictionary<string, object> KartRow(string kart)
        {
            var upgrades = J.Map(state, "ownKartsUpgradeInfo");
            var row = J.M("kart", kart);
            object definition;
            bool known = J.Map(limits, "vehicles").TryGetValue(kart, out definition);
            row["type"] = known ? J.S(J.D(definition)["kartType"]).Replace("EKtKartType::", "") : "";
            row["hasData"] = KartBodies.Has(kart);
            if (!upgrades.ContainsKey(kart)) { row["owned"] = false; return row; }
            var upgrade = J.D(upgrades[kart]);
            var info = J.Map(upgrade, "gearInfo");
            row["owned"] = true;
            row["grade"] = J.I(upgrade["grade"]);
            row["level"] = J.I(upgrade["level"]);
            row["engine"] = J.I(upgrade["engineType"]);
            row["gear"] = Spent(kart, upgrade, J.Map(info, "gearSettings"));
            row["gearBudget"] = J.I(J.Get(info, "totalGearCount", 51));
            row["tunable"] = known && J.S(J.D(definition)["kartType"]) == "EKtKartType::Speed";
            return row;
        }

        /// <summary>把一台车拉到当前引擎允许的最高等级。</summary>
        public string MaxGrade(string kart)
        {
            var upgrades = J.Map(state, "ownKartsUpgradeInfo");
            if (!upgrades.ContainsKey(kart)) return "该车不在存档里";
            var upgrade = J.D(upgrades[kart]);
            var rules = J.Map(upgradeRules, "definition");
            var grades = J.Map(upgradeRules, "grades");
            if (J.List(rules, "UnupgradableKart").Contains(kart)) return "该车不可升级";
            long max = J.I(grades[J.S(rules["MaxGrade"])]);
            long grade = J.I(upgrade["grade"]);
            long effective = grade == -1 || grade == 255 ? J.I(J.Map(upgradeVehicles, "baseGrades")[kart]) : grade;
            if (effective >= max) return "已是最高等级";
            upgrade["grade"] = max;
            upgrade["level"] = 0;
            Save();
            return "等级 " + effective + " → " + max;
        }

        /// <summary>把某台车的可调齿轮拉满（受客户端齿轮上限与 51 点预算约束）。</summary>
        public string MaxGears(string kart)
        {
            var upgrades = J.Map(state, "ownKartsUpgradeInfo");
            if (!upgrades.ContainsKey(kart)) return "该车不在存档里";
            var upgrade = J.D(upgrades[kart]);
            var info = J.Map(upgrade, "gearInfo");
            var settings = J.Map(info, "gearSettings");
            long budget = J.I(J.Get(info, "totalGearCount", 51));
            var targets = new List<KeyValuePair<string, long>>();
            foreach (var name in GearRules.Keys)
            {
                var allowed = GearValues(kart, upgrade, name);
                if (allowed == null || allowed.Count == 0) continue;
                long best = allowed.Max(v => J.I(v));
                targets.Add(new KeyValuePair<string, long>(name, best));
            }
            // 预算有限：按“每点加成”顺序填，先填便宜的有效项，剩余点数再补
            var order = targets.OrderByDescending(p => Priority(p.Key)).ToList();
            foreach (var pair in targets) settings[pair.Key] = 0L;
            long used = 0;
            foreach (var pair in order)
            {
                long cost = pair.Value;
                if (used + cost > budget) continue;
                settings[pair.Key] = cost;
                used += cost;
            }
            info["remainGearCount"] = budget - used;
            Save();
            return "齿轮已分配 " + used + "/" + budget;
        }

        static int Priority(string name)
        {
            switch (name)
            {
                case "DriftEscapeForce": return 100;
                case "BoosterTime": return 90;
                case "TransAccelFactor": return 80;
                case "DriftMaxGauge": return 70;
                case "DraftMulAccelFactor": return 60;
                case "BoosterAccel": return 55;
                case "DriftBoostFactorSpeed": return 50;
                case "ForceSlipEscapeFactor": return 40;
                case "DriftGaugePreservePercent": return 30;
                default: return 10;
            }
        }

        public string ResetGears(string kart)
        {
            var upgrades = J.Map(state, "ownKartsUpgradeInfo");
            if (!upgrades.ContainsKey(kart)) return "该车不在存档里";
            var upgrade = J.D(upgrades[kart]);
            var info = J.Map(upgrade, "gearInfo");
            var settings = J.Map(info, "gearSettings");
            foreach (var rule in GearRules)
                if (J.B(J.D(rule.Value)["tunable"])) settings[rule.Key] = 0L;
            info["remainGearCount"] = J.I(J.Get(info, "totalGearCount", 51));
            info["hadReset"] = 1;
            Save();
            return "齿轮已重置";
        }

        // ---------- 请求处理 ----------
        public Dictionary<string, object> Apply(Dictionary<string, object> request, Dictionary<string, object> response)
        {
            response = J.D(J.Copy(response));
            try
            {
                Handle(request, response);
                Save();
            }
            catch (ArgumentException e)
            {
                log("拒绝请求 " + J.S(request["_type"]) + "：" + e.Message);
                throw;
            }
            return response;
        }

        void Handle(Dictionary<string, object> q, Dictionary<string, object> r)
        {
            string t = J.S(q["_type"]);
            switch (t)
            {
                case "PqLoginComplete":
                    // 实测：登录完成时推 PcQuickChatList 会让本机客户端立刻优雅断开（code=1000），
                    // 所以这里不再推送。快捷语本来就有 PqQuickChatUpdate 独立请求通道，不影响功能。
                    if (!Diagnostics.QuietLogin && Diagnostics.PushOn("balloon"))
                        J.EnsureList(r, "_localNotifications").Add(Performance != null ? Performance.BalloonNotice(state) : J.M("_type", "PcBalloonEffectUpdated", "balloonEffect", J.M("param", J.M(), "effect", J.L())));
                    // 全部物品在登录完成时用一次库存增量下发。客户端只认这种增量结构，
                    // 放在 PrLogin/PrInventory 的 itemList 里它不会当成“新获得”。
                    if (!Diagnostics.QuietLogin && Diagnostics.PushOn("inventory"))
                        J.EnsureList(r, "_localNotifications").Add(J.M("_type", "PcInventoryUpdated", "inventoryDataDiff", InventoryDiff()));
                    break;

                case "PqCheckString":
                    r["_type"] = "PrCheckString";
                    r["notSupportedLetter"] = "";
                    break;

                case "PqRiderNameChangeReserve":
                case "PqRiderNameDuplicateCheck":
                case "PqSetRiderName":
                    {
                        string name = J.S(q["riderName"]);
                        J.Need(!String.IsNullOrWhiteSpace(name) && name.Length <= 64 && !name.Any(c => c < 32 || Char.IsSurrogate(c)), "名字不合法");
                        r["_type"] = "Pr" + t.Substring(2);
                        r["notSupportedLetter"] = "";
                        if (t == "PqRiderNameChangeReserve") state["pendingRiderName"] = name;
                        else if (t == "PqSetRiderName") { state["riderName"] = name; state.Remove("pendingRiderName"); }
                        break;
                    }
                case "PqRiderNameChangeConfirm":
                    r["_type"] = "PrRiderNameChangeConfirm";
                    if (state.ContainsKey("pendingRiderName")) { state["riderName"] = state["pendingRiderName"]; state.Remove("pendingRiderName"); }
                    r["changeRiderName"] = J.Get(state, "riderName", "");
                    break;
                case "PqRiderNameChangeInfo":
                    r["_type"] = "PrRiderNameChangeInfo";
                    r["riderNameChange"] = J.M("changeCount", 0, "changeDate", "0001-01-01T00:00:00Z");
                    break;

                case "PqOptionSettingUpdate":
                    state["optionSetting"] = J.Copy(q["optionSetting"]);
                    break;

                case "PqSetClientStage":
                    // 客户端会把自己当前所在的界面阶段报给服务端（进房间那一刻报的是 Lobby）。
                    // 应答里必须把 stage 原样带回：只回 result.code 时客户端认为阶段切换没被
                    // 受理，房间页会停在「待机中」、所有按钮点不动、地图面板拿不到赛道。
                    r["_type"] = "PrSetClientStage";
                    r["stage"] = J.Get(q, "stage", "Lobby");
                    // 进大厅时补推等级和本周卢币额度：登录快照里没有等级字段，
                    // 不推的话大厅一直显示 LV1，要等跑完一局加经验才恢复（用户实测现象）。
                    if (J.S(J.Get(q, "stage", "Lobby")) == "Lobby")
                    {
                        var warm = J.L();
                        warm.Add(J.M("_type", "PcLevelUpdated", "level", (long)RiderLevelValue));
                        warm.Add(J.M("_type", "PcPlayLucciUpdated", "playLucci", PlayLucci()));
                        Gateway.PushLater(1500, warm);
                    }
                    break;

                case "PqItemPresetOnUpdate":
                    {
                        var preset = J.D(J.Copy(q["itemPreset"]));
                        var items = J.Map(preset, "itemMap");
                        var oldItems = J.Map(J.Map(state, "itemPresetOn"), "itemMap");
                        object oldKart = J.Get(oldItems, "Kart"), kart = J.Get(items, "Kart");
                        Remember();
                        object saved;
                        bool resetWheel = !J.Same(kart, oldKart) && J.Same(J.Get(items, "PartWheel"), J.Get(oldItems, "PartWheel"));
                        if (!J.Same(kart, oldKart) && kart is string && J.EnsureMap(state, "vehiclePresets").TryGetValue((string)kart, out saved))
                        {
                            foreach (string slot in VehicleSlots) items.Remove(slot);
                            J.Put(items, J.D(J.Copy(J.Map(J.D(saved), "itemMap"))));
                            preset.Remove("livery");
                            if (J.D(saved).ContainsKey("livery")) preset["livery"] = J.Copy(J.D(saved)["livery"]);
                            resetWheel = false;
                        }
                        state["itemPresetOn"] = J.D(J.Copy(preset));
                        Remember();
                        r["_type"] = "PrItemPresetOnUpdate";
                        r["itemPreset"] = preset;
                        break;
                    }

                case "PqItemEquipmentOnUpdate":
                    state["itemEquipmentOn"] = J.D(J.Copy(q["itemEquipment"]));
                    r["_type"] = "PrItemEquipmentOnUpdate";
                    r["itemEquipment"] = J.Copy(state["itemEquipmentOn"]);
                    break;

                case "PqItemPresetSave":
                case "PqItemPresetLoad":
                case "PqItemPresetDelete":
                case "PqItemPresetUpdateName":
                    {
                        long slotIndex = J.I(q["itemPresetIdx"]);
                        J.Need(slotIndex >= 0 && slotIndex <= 99, "预设槽位非法");
                        var slots = J.EnsureList(state, "itemPresetSlotVector");
                        int i = (int)slotIndex;
                        if (t == "PqItemPresetSave")
                        {
                            while (slots.Count <= i) slots.Add(J.M("name", "", "itemPreset", J.M()));
                            slots[i] = J.M("name", q["name"], "itemPreset", J.Copy(state["itemPresetOn"]));
                            r["_type"] = "PrItemPresetSave";
                            r["v"] = J.Copy(slots[i]);
                            r["itemPresetIdx"] = i;
                        }
                        else
                        {
                            J.Need(i < slots.Count && J.Truth(J.Get(J.D(slots[i]), "itemPreset")), "预设槽位为空");
                            r["_type"] = "Pr" + t.Substring(2);
                            if (t == "PqItemPresetLoad") { state["itemPresetOn"] = J.Copy(J.D(slots[i])["itemPreset"]); Remember(); r["itemPreset"] = state["itemPresetOn"]; }
                            else if (t == "PqItemPresetDelete") { slots[i] = J.M("name", "", "itemPreset", J.M()); r["itemPresetIdx"] = i; }
                            else { J.D(slots[i])["name"] = q["name"]; r["itemPresetIdx"] = i; r["name"] = q["name"]; }
                        }
                        break;
                    }

                case "PqExtendItemPresetSlot":
                    {
                        var slots = J.EnsureList(state, "itemPresetSlotVector");
                        if (slots.Count < 100) slots.Add(J.M("name", "", "itemPreset", J.M()));
                        r["_type"] = "PrExtendItemPresetSlot";
                        r["slotNum"] = slots.Count;
                        break;
                    }

                case "PqKartUpgrade":
                    Upgrade(q, r);
                    break;

                case "PqUseSkillPointItem":
                case "PqUseSkillPointItemJ":
                    UseSkillPointItem(q, r);
                    break;

                case "PqKartGearSet":
                case "PqKartGearReset":
                    Gears(q, r);
                    break;

                case "PqBalloonUpgrade":
                    {
                        string item = J.S(q["itemId"]);
                        var defs = J.Map(balloonRules, "balloonDef");
                        J.Need(defs.ContainsKey(item), "未知气球");
                        long grade = J.I(q["targetGrade"]);
                        long current = J.I(J.Get(J.D(J.Get(J.Map(state, "balloon"), item, J.M())), "grade", 0));
                        J.Need(grade >= current && grade <= J.I(balloonRules["maxGrade"]), "气球等级非法");
                        J.EnsureMap(state, "balloon")[item] = J.M("grade", grade);
                        r["_type"] = "PrBalloonUpgrade";
                        J.EnsureList(r, "_localNotifications").Add(J.M("_type", "PcBalloonUpgrade", "change", J.M(item, J.M("grade", grade))));
                        break;
                    }

                case "PqRegisterMatch":
                    RegisterMatch(q, r);
                    break;

                case "PqCancelMatch":
                    if (room.QuickPrepared) room.Reset();
                    r["_type"] = "PrPacket";
                    r["result"] = J.M("code", 0L, "desc", "");
                    break;

                case "PqCreateCustomGame":
                    CreateRoom(q, r);
                    break;

                case "PqCustomGameKickedList":
                    // 客户端里真的存在 PrCustomGameKickedList 这个应答类，必须回真名；
                    // 本地房间没人被拉黑，给空名单即可。
                    r["_type"] = "PrCustomGameKickedList";
                    // 房间类应答必须带会话号，否则客户端会把这条应答当成“不在房间”，
                    // 随后进房握手不闭合。
                    r["sessionId"] = room.SessionId;
                    r["result"] = J.M("code", 0L, "desc", "");
                    r["kickedList"] = J.L();
                    break;

                case "PqChangeCustomGameSetting":
                case "PqAddCustomGameAiMember":
                case "PqKickCustomGameMember":
                case "PqCustomGameSetReady":
                case "PqJoinCustomGame":
                    UpdateRoom(t, q, r);
                    break;

                case "PqPlayCustomGame":
                case "PqPreStartTrackSel":
                    StartRoom(t, q, r);
                    break;

                case "PqLeaveCustomGame":
                case "PqAbortCustomGame":
                    LeaveRoom(t, r);
                    break;

                case "PqTimeAttackStart":
                    {
                        var activeKart = J.S(J.Map(J.Map(state, "itemPresetOn"), "itemMap")["Kart"]);
                        state["activeRace"] = J.M("gameId", r["gameId"], "trackId", q["trackId"],
                            "beginnerFlag", J.Get(state, "beginnerFlag", 0), "itemPresetOn", J.Copy(state["itemPresetOn"]),
                            "itemEquipmentOn", J.Copy(J.Get(state, "itemEquipmentOn", J.M())),
                            "upgrade", J.Copy(J.Map(state, "ownKartsUpgradeInfo")[activeKart]));
                        break;
                    }

                case "PqTimeAttackUpdate":
                    RaceResult(q, r);
                    break;

                case "PqQuickChatUpdate":
                    {
                        long index = J.I(q["idx"]);
                        string text = J.S(q["quickChat"]);
                        J.Need(index >= 0 && index < 32, "快捷语槽位非法");
                        var chats = J.EnsureList(state, "quickChatList");
                        while (chats.Count <= index) chats.Add("");
                        chats[(int)index] = text;
                        break;
                    }
            }

            if (Performance != null) Performance.Apply(state, q, r);
            Project(q, r);

            // 客户端把 PrLogin/PrInventory 的 itemList 当“持有清单”解析：元素必须是
            // "物品id,数量" 这样的字符串（真服就是这格式，见 assets/responses.json 里抓到的
            // PrInventory 样本）。三种货币就在 inventoryDataCash 里：
            //   Cash:503000001 = 卢币、Cash:502000009 = K 币、Cash:504000001 = 里程。
            // 以前这里统一回空表，结果界面上的钱永远是 0（商店三行全 0、简介页读不到余额），
            // 结算明明加了卢币也看不见。
            if (t == "PqLogin" || t == "PqInventory")
                foreach (var key in new List<string>(r.Keys))
                    if (key.StartsWith("inventoryData", StringComparison.Ordinal))
                    {
                        var bag = J.Get(J.EnsureMap(state, "inventory"), key) as Dictionary<string, object>;
                        var list = new List<object>();
                        if (bag != null) foreach (object entry in J.List(bag, "itemList")) list.Add(entry);
                        r[key] = J.M("itemList", list);
                    }
        }

        void Remember()
        {
            var preset = J.Map(state, "itemPresetOn");
            var items = J.Map(preset, "itemMap");
            var custom = J.Map(state, "customPresets");
            string kart = J.Get(items, "Kart") as string;
            if (!String.IsNullOrEmpty(kart))
            {
                var saved = J.M("itemMap", items.Where(p => VehicleSlots.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value));
                if (preset.ContainsKey("livery")) saved["livery"] = J.Copy(preset["livery"]);
                J.EnsureMap(state, "vehiclePresets")[kart] = saved;
                var livery = J.Get(preset, "livery") as Dictionary<string, object>;
                object id = livery == null ? "" : J.Get(livery, "liveryId", "");
                J.Map(custom, "kartPreset")[kart] = (J.NumericId(id) ? J.S(id) : "") + "," + J.S(J.Get(items, "PartWheel", ""));
            }
            string character = J.Get(items, "Character") as string;
            if (!String.IsNullOrEmpty(character))
                J.Map(custom, "charPreset")[character] = String.Join(",", "Costume MotionFinish MotionRetire MotionVictory MotionDefeat".Split(' ')
                    .Select(k => J.S(J.Get(items, k, ""))));
        }

        // ---------- 本地比赛房间（练习场 / 单人模式） ----------
        //
        // 客户端点「练习场」后：PqCreateCustomGame → 必须回一份 PcCustomGame 房间快照，
        // 否则界面停在创建中、不再发任何请求（这就是之前“进度条不动”的现场）。
        // 房间里的设置全部是客户端自己发来的，我们只做保存和回显。

        void RegisterMatch(Dictionary<string, object> q, Dictionary<string, object> r)
        {
            object rawQueue = J.Get(q, "queue", J.L());
            var wrapped = rawQueue as Dictionary<string, object>;
            if (wrapped != null) rawQueue = J.Get(wrapped, "gameModes", J.L());
            var queue = J.A(rawQueue);
            J.Need(queue.Count == 1, "匹配队列必须只选一个玩法");
            var selected = J.D(queue[0]);
            long mode = J.I(J.Get(selected, "raceMode", 0));
            string modeProfile = J.S(J.Get(selected, "profile", ""));
            J.Need(mode > 0, "匹配玩法非法");

            room.Reset();
            room.SessionId = RoomService.LocalSessionId;
            room.Setting = J.M("_type", "CsRaceGame", "track", "Roulette_A01",
                "gameMode", J.M("raceMode", mode, "profile", modeProfile), "lap", 999L,
                "levelOption", "", "customGameOption", "");
            room.QuickPrepared = true;
            room.SnapshotPushed = false;
            PickAiRoster();

            r["_type"] = "PrRegisterMatch";
            r["result"] = J.M("code", 0L, "desc", "");
            r["mmTicket"] = room.SessionId;
            r["useDefaultLatencyInfo"] = J.B(J.Get(q, "useDefaultLatencyInfo", true));
            J.EnsureList(r, "_localNotifications").Add(
                J.M("_type", "PcPartyCreateJoinCustomGame", "sessionId", room.SessionId));
            log("大厅匹配已转本地房间：玩法 " + mode + "，ticket=" + room.SessionId + "，请求=" + J.Write(q));
        }

        void CreateRoom(Dictionary<string, object> q, Dictionary<string, object> r)
        {
            // 右下角匹配会先发 RegisterMatch，再发 Create/Join 完成原生进房流程。
            // 这条续接必须保留刚才发的 ticket 和 AI 名单，不能重新生成会话。
            bool preserveQuickRoom = room.QuickPrepared && room.Joined;
            if (!preserveQuickRoom)
            {
                room.Reset();
                PickAiRoster();
            }
            room.SessionId = RoomService.LocalSessionId;
            room.QuickPrepared = false;
            room.Setting = NormalizeRoom(J.D(J.Copy(J.Get(q, "setting", J.M()))));
            // 建房默认就是「随机地图」（Roulette_A01）。客户端本地没有这条赛道，
            // 面板会停在占位文案 + 空背景，所以建房当下就抽成一条真赛道。
            room.LastSettingBody = J.Write(J.Get(q, "setting", J.M()));
            ResolveTrackAtStart();
            room.ObserverMode = J.B(J.Get(q, "observerMode", false));
            room.HideGameKey = J.B(J.Get(q, "hideGameKey", false));
            // 房主是房主，天然算“已准备”：给 0 的话开始按钮会一直显示「待机中」。
            room.ReadyState = 1;

            r["_type"] = ReplyTypes.Room(J.S(q["_type"]));
            r["result"] = J.M("code", 0L, "desc", "");
            // 客户端建房时会校验会话号；只回 result 会在随后的房间解析阶段主动断开。
            r["sessionId"] = room.SessionId;
            log("建房应答：" + J.Write(r));

            var notes = J.EnsureList(r, "_localNotifications");
            // 客户端必须在应答之外收到 PcPartyCreateJoinCustomGame + PcCustomGame，
            // 只内联在应答里会被判为建房失败（实测直接弹失败），不能省。
            notes.Add(J.M("_type", "PcPartyCreateJoinCustomGame", "sessionId", room.SessionId));
            var snapshot = RoomSnapshot();
            notes.Add(snapshot);
            room.SnapshotPushed = true;

            log("创建本地房间 " + room.SessionId + " 设置=" + J.Write(room.Setting));
            log("房间快照：" + J.Write(snapshot));
        }

        /// <summary>随机地图选择器 id 不是赛道资源名，必须在进房快照里落成真实赛道。</summary>
        static bool IsTrackSelector(string id)
        {
            return id == "Roulette_A01" || id == "Random_R01" || id == "Random_R02";
        }

        /// <summary>
        /// 赛道索引里的 mask 按玩法分组：bit0=道具、bit1=速度、bit2=特殊。
        /// raceMode 4 属速度组，需要 mask 含 bit1（与参考实现 TrackSupports 一致），
        /// 否则抽到的赛道客户端准备资源时仍会判定建房失败。
        /// </summary>
        static bool TrackSupports(int mask, long raceMode)
        {
            if (mask < 0 || mask > 31) return false;
            int bit;
            if (raceMode == 104 || raceMode == 108) bit = 4;
            else if (raceMode >= 105 && raceMode <= 107) bit = 3;
            else if (raceMode >= 1 && raceMode <= 3) bit = 2;
            else bit = 1;
            return (mask & (1 << bit)) != 0;
        }

        /// <summary>
        /// 房间设置原样回显，一个字都不改。
        ///
        /// 历史教训：以前把「随机地图」选择器（Roulette_A01）改写成随机抽到的真实赛道，
        /// 结果客户端发现“房间里的图和我要的不一样”，立刻重发 PqChangeCustomGameSetting，
        /// 我们又改一次 → 死循环。实测一分钟内刷了 4409 条，界面全被刷住：开始按钮「待机中」、
        /// 离开/设置/选图全都点不动。随机地图就让它留在选择器状态，真抽赛道放到开赛时做。
        /// </summary>
        Dictionary<string, object> NormalizeRoom(Dictionary<string, object> setting)
        {
            if (setting == null) return J.M();
            // 只做一次“同一份设置不重写”的保护，字段一律不动。
            return setting;
        }

        /// <summary>开赛时把「随机地图」选择器落成一条当前玩法支持的真实赛道。</summary>
        bool ResolveTrackAtStart()
        {
            if (room.Setting == null) return false;
            string track = J.S(J.Get(room.Setting, "track", ""));
            if (!IsTrackSelector(track)) return false;
            long raceMode = J.I(J.Get(J.Map(room.Setting, "gameMode"), "raceMode", 4L));
            var pool = new List<string>();
            foreach (object row in J.List(Bundle.Data("track-index"), "tracks"))
            {
                var entry = J.D(row);
                string id = J.S(J.Get(entry, "id", ""));
                if (id.Length == 0 || IsTrackSelector(id)) continue;
                if (!TrackSupports((int)J.I(J.Get(entry, "mask", -1)), raceMode)) continue;
                pool.Add(id);
            }
            if (pool.Count == 0)
                pool = tracks.Where(t => t is string && !String.IsNullOrEmpty((string)t)
                    && !IsTrackSelector((string)t)).Select(J.S).ToList();
            if (pool.Count == 0) return false;
            string real = pool[roomDice.Next(pool.Count)];
            room.Setting["track"] = real;
            log("开赛随机赛道 " + track + " → " + real + "（raceMode=" + raceMode + "）");
            return true;
        }

        /// <summary>每次建房重新抽一份角色/车池，并按 1..7 席摆 7 个随机 AI。</summary>
        void PickAiRoster()
        {
            var items = J.Map(J.Map(state, "itemPresetOn"), "itemMap");
            string playerChar = J.S(J.Get(items, "Character", ""));
            string playerKart = J.S(J.Get(items, "Kart", ""));
            if (playerKart.Length == 0) playerKart = RaceKart();

            var chars = new List<string>();
            var seen = new HashSet<string>();
            foreach (var value in J.D(state["inventory"]).Values)
                foreach (var entry in J.List(J.D(value), "itemList"))
                {
                    string id = J.S(entry).Split(',')[0];
                    if (id.StartsWith("Character:1", StringComparison.Ordinal) && id != playerChar && seen.Add(id)) chars.Add(id);
                }
            var karts = OwnedKarts().Where(k => k != playerKart).ToList();
            Shuffle(chars);
            Shuffle(karts);
            if (chars.Count == 0) chars.Add(playerChar);
            if (karts.Count == 0) karts.Add(playerKart);
            room.AiChars.Clear();
            room.AiChars.AddRange(chars);
            room.AiKarts.Clear();
            room.AiKarts.AddRange(karts);

            // 七席是建房默认阵容，不是协议下限：踢掉后从活跃名单移除，快照不再自动补位，
            // 客户端「添加 AI」时再按空席位补一个全新的随机成员。
            for (long slot = 1; slot <= 7; slot++) room.AiSeats[slot] = NewAiSeat();
            log("房间 AI 名单：" + String.Join("，", room.AiSeats.Select(p => "席" + p.Key + " " + p.Value.Name + " " + p.Value.Character + "/" + p.Value.Kart).ToArray()));
        }

        /// <summary>新 AI 成员：昵称尽量不与房间内重名，角色/车从本局池子里随机。</summary>
        AiSeat NewAiSeat()
        {
            var used = new HashSet<string>(room.AiSeats.Values.Select(s => s.Name));
            var names = AiRiderNames.Where(n => !used.Contains(n)).ToList();
            if (names.Count == 0) names = AiRiderNames.ToList();
            // 角色也去重：房间里的外观由 costume 决定（角色 1NN → 服装 2NN000001），
            // 两个成员抽到同一角色就会和玩家／彼此长得一模一样——用户反馈过“AI 和玩家相同”。
            var takenChars = new HashSet<string>(room.AiSeats.Values.Select(s => s.Character));
            takenChars.Add(J.S(J.Get(J.Map(J.Map(state, "itemPresetOn"), "itemMap"), "Character", "")));
            var freeChars = room.AiChars.Where(c => !takenChars.Contains(c)).ToList();
            var charPool = freeChars.Count > 0 ? freeChars : room.AiChars;
            string character = charPool.Count == 0 ? "" : charPool[roomDice.Next(charPool.Count)];
            var seat = new AiSeat
            {
                Name = names[roomDice.Next(names.Count)],
                Character = character,
                Costume = CostumeFor(character),
                Kart = room.AiKarts.Count == 0 ? RaceKart() : room.AiKarts[roomDice.Next(room.AiKarts.Count)]
            };
            return seat;
        }

        /// <summary>
        /// 角色 id 推默认服装 id：Character:100000043 → Costume:243000001
        /// （角色 1NN → 服装 2NN000001，与 pak 里 AICharacterPreset 的配对完全一致：
        /// 100000001→201000001、100000009→209000001 …）。
        /// 客户端房间里的外观是 costume 决定的，chId 它不读——这就是之前七个 AI
        /// 全穿成房主那套的直接原因。
        /// </summary>
        internal static string CostumeFor(string character)
        {
            if (String.IsNullOrEmpty(character)) return "";
            string id = character.Split(',')[0];
            int colon = id.IndexOf(':');
            string digits = colon >= 0 ? id.Substring(colon + 1) : id;
            long value;
            if (!long.TryParse(digits, out value)) return "";
            long index = value % 1000;              // 100000043 → 43
            string candidate = "Costume:2" + index.ToString("D2") + "000001";
            if (CostumeExists(candidate)) return candidate;
            // 表里没有就退回该角色的第一套服装（2NN000001），再不行给空串由客户端取默认。
            return candidate;
        }

        static bool CostumeExists(string costume)
        {
            try
            {
                var defaults = J.Map(Bundle.Data("local-costume-rules"), "defaults");
                return defaults.ContainsKey(costume);
            }
            catch { return true; }
        }

        void Shuffle(List<string> values)
        {
            for (int i = values.Count - 1; i > 0; i--)
            {
                int j = roomDice.Next(i + 1);
                string t = values[i]; values[i] = values[j]; values[j] = t;
            }
        }


        void UpdateRoom(string type, Dictionary<string, object> q, Dictionary<string, object> r)
        {
            if (!room.Joined) CreateRoom(q, r);
            bool lastSettingFresh = true;
            if (type == "PqChangeCustomGameSetting" && q.ContainsKey("setting"))
            {
                string raw = J.Write(J.Get(q, "setting", J.M()));
                bool fresh = raw != room.LastSettingBody;
                room.LastSettingBody = raw;
                lastSettingFresh = fresh;
                if (fresh)
                {
                    var next = J.D(J.Copy(J.Get(q, "setting", J.M())));
                    string track = J.S(J.Get(next, "track", ""));
                    if (IsTrackSelector(track))
                    {
                        // 「随机地图」只是个选择器 id，客户端表里没有这条赛道，
                        // 面板就会停在「트랙명」占位、背景空白。所以立刻落成一条真赛道；
                        // 已经抽过就沿用，绝不重抽（重抽会让界面一直变，客户端就一直重发）。
                        string keep = J.S(J.Get(room.Setting, "track", ""));
                        if (IsTrackSelector(keep) || keep.Length == 0) { room.Setting = next; ResolveTrackAtStart(); }
                        else next["track"] = keep;
                    }
                    room.Setting = next;
                    log("房间设置更新：" + J.Write(room.Setting));
                }
            }
            if (type == "PqAddCustomGameAiMember")
            {
                // 客户端发的是席位号 slot；旧版本没带时才分配下一个空位。
                long requested = J.I(J.Get(q, "slot", -1L));
                long slot = requested >= 1 && requested <= 7 && !room.AiSeats.ContainsKey(requested)
                    ? requested : room.NextFreeSlot();
                if (slot > 0)
                {
                    // 每次加入都是一张新面孔，不复用刚被踢掉那位。
                    var seat = NewAiSeat();
                    room.AiSeats[slot] = seat;
                    log("房间加入 AI：席位 " + slot + " " + seat.Name + "（共 " + room.AiCount + " 个）");
                }
                else log("房间加入 AI：没有空席位，忽略");
                room.ReadyState = 0;
            }
            if (type == "PqKickCustomGameMember")
            {
                // 原生踢人协议使用 slot（1..7）；兼容早期把 joinId 当席位发来的请求。
                long slot = J.I(J.Get(q, "slot", -1L));
                if (slot < 1 && q.ContainsKey("joinId")) slot = J.I(q["joinId"]) - 1;
                string who = null;
                if (slot >= 1 && slot <= 7 && room.AiSeats.ContainsKey(slot))
                {
                    who = room.AiSeats[slot].Name;
                    room.AiSeats.Remove(slot);
                }
                room.ReadyState = 0;
                log("房间踢出 AI：席位 " + slot + (who != null ? "，" + who + " 已移除" : "，该席位当前无人") +
                    "（余 " + room.AiCount + " 个）");
            }
            if (type == "PqCustomGameSetReady")
                room.ReadyState = J.B(J.Get(q, "ready", J.Get(q, "readyState", true))) ? 1L : 0L;

            r["_type"] = ReplyTypes.Room(type);
            r["result"] = J.M("code", 0L, "desc", "");
            // 房间类请求留痕：同一种请求连续刷屏时只打前 3 条和每第 100 条，
            // 客户端一旦重发风暴，日志才不会被淹掉（历史上真刷过 4409 条）。
            bool repeated = type == lastRoomLogType;
            lastRoomLogCount = repeated ? lastRoomLogCount + 1 : 1;
            lastRoomLogType = type;
            if (!repeated || lastRoomLogCount <= 3 || lastRoomLogCount % 100 == 0)
                log("房间请求 " + type + " -> " + J.S(r["_type"]) +
                    (lastRoomLogCount > 1 ? "（连续第 " + lastRoomLogCount + " 次）" : "") + " 请求体=" + J.Write(q));
            // 房间类应答必须带会话号：只回 result 时客户端会 300ms 一次连环重发。
            r["sessionId"] = room.SessionId;
            // 自定义房在 Create 时已推过快照，Join 不能重推（会触发 Join/推送循环）。
            // 右下角匹配只发了进房通知，客户端随后发 Join，此时才需要补完整快照。
            //
            // 改设置是唯一必须节流的请求：客户端每收到一次 PcCustomGame 就会重绑房间界面，
            // 重绑又会把设置再发一遍 —— 我们每来一条就推一次快照，等于把循环续上
            // （实测一分钟 4409 条）。所以只有“真的换了设置”才推，重复的只回应答。
            if (type == "PqChangeCustomGameSetting" && lastSettingFresh == false)
            {
                // 纯应答，不推快照。
            }
            else if (type != "PqJoinCustomGame")
            {
                var snapshot = RoomSnapshot();
                J.EnsureList(r, "_localNotifications").Add(snapshot);
                room.SnapshotPushed = true;
            }
            else if (!room.SnapshotPushed)
            {
                var snapshot = RoomSnapshot();
                J.EnsureList(r, "_localNotifications").Add(snapshot);
                room.SnapshotPushed = true;
                log("匹配 Join 后补推房间快照 " + room.SessionId);
            }
        }

        void StartRoom(string type, Dictionary<string, object> q, Dictionary<string, object> r)
        {
            if (!room.Joined) CreateRoom(q, r);
            // 开赛这一刻才把「随机地图」抽成真实赛道：房间里显示随机选择器不会触发刷屏，
            // 真抽出来的赛道只用在开赛包里。
            ResolveTrackAtStart();
            var track = J.S(J.Get(room.Setting, "track", ""));
            var mode = J.Get(J.Map(room.Setting, "gameMode"), "raceMode", "");
            room.PlayCount++;
            log("客户端请求开赛（" + type + "）：赛道 " + track + "，模式 " + J.Write(mode) +
                "，圈数 " + J.Write(J.Get(room.Setting, "lap", "")) + "，AI " + room.AiCount + " 个");
            r["_type"] = ReplyTypes.Room(type);
            r["result"] = J.M("code", 0L, "desc", "");
            r["sessionId"] = room.SessionId;
            J.EnsureList(r, "_localNotifications").Add(RoomSnapshot());
        }

        void LeaveRoom(string type, Dictionary<string, object> r)
        {
            if (room.Joined)
            {
                var last = RoomSnapshot();
                last["infoValid"] = false;
                J.EnsureList(r, "_localNotifications").Add(last);
                log("离开本地房间 " + room.SessionId);
            }
            room.Reset();
            r["_type"] = ReplyTypes.Room(type);
            r["result"] = J.M("code", 0L, "desc", "");
            r["sessionId"] = "";
        }

        /// <summary>房间快照：客户端界面靠它渲染席位、开始按钮和地图名。</summary>
        /// <summary>
        /// 房间快照的不同变体，只给本地调试口用（/debug/room?variant=N）。
        /// 房间界面到底是哪一块没吃上数据，靠这个不用重启游戏逐项试：
        /// 0=当前实现 1=不带 session 2=session 换成 CustomGameSetting 3=session 空对象
        /// 4=0 且 trackSetDone 5=成员不带扩展字段。
        /// </summary>
        public Dictionary<string, object> SnapshotVariant(int variant)
        {
            var snapshot = RoomSnapshot();
            var info = J.D(snapshot["info"]);
            switch (variant)
            {
                case 1: info.Remove("session"); break;
                case 2:
                    {
                        var setting = J.D(J.Copy(room.Setting));
                        setting["_type"] = "CustomGameSetting";
                        info["session"] = setting;
                        break;
                    }
                case 3: info["session"] = J.M(); break;
                case 4:
                    info["trackSet"] = true; info["trackSetDone"] = true;
                    break;
                case 5:
                    {
                        var slim = J.L();
                        foreach (object raw in J.List(info, "members"))
                        {
                            var m = J.D(raw);
                            foreach (string drop in new[] { "chId", "state", "ai", "joinId", "crossPlay" }) m.Remove(drop);
                            slim.Add(m);
                        }
                        info["members"] = slim;
                        break;
                    }
            }
            return snapshot;
        }

        Dictionary<string, object> RoomSnapshot()
        {
            var members = J.L();
            members.Add(Member(0));
            // 默认预填七个 AI，但玩家踢掉后只发实际仍在房间的席位；
            // 0..7 个 AI 都是合法阵容，快照不能把已踢出的成员重新带回来。
            foreach (long slot in room.AiSlots) members.Add(Member(slot));
            var info = J.M(
                "bossAccountId", J.S(rankIdentity["accountId"]),
                // 房主身份：控件靠它判断“我是不是房主”，缺了它开始/设置/踢人这些
                // 房主专属按钮会全部不可用（点击无反应）。
                "customGameBossId", J.S(rankIdentity["accountId"]),
                "gameKey", "", "hideGameKey", room.HideGameKey,
                "session", room.Setting, "maxMemberCount", 8L, "members", members,
                "observerMode", room.ObserverMode, "observers", J.L(),
                "gameOption", J.M("hideKart", false, "hideCharacter", false),
                // 下面这些是 CsSessionPreparationInfo 里真实存在的字段。
                // 客户端会直接遍历其中的数组，缺字段拿到 null 会在渲染房间时炸掉，
                // 所以空集合一律显式给出来，而不是省略。
                "kickedList", J.L(), "gameNum", 0L,
                "sessionReqId", 0L, "abortedSessionReqId", 0L,
                "trackUserList", J.L(), "selTrackUserList", J.L(),
                "trackSet", false, "trackSetTime", "", "trackSetDone", false, "bfTrack", false,
                // team/raceResult 在客户端协议里是对象，不是数组。类型发错会让客户端
                // 在收房帧后主动 close（曾表现为“与服务器断开连接”）。
                // player 必须指出“本机玩家是哪一席”，空对象时房间页拿不到自己，
                // 开始按钮会一直停在「待机中」且整页按钮不响应。
                "gameData", J.M("player", J.Copy(members[0]),
                    "player_Key", J.S(rankIdentity["accountId"]),
                    "team", J.M(), "raceResult", J.M(),
                    "adUrl", "", "trackVoteLimitTime", 0L));
            return J.M("_type", "PcCustomGame", "sessionId", room.SessionId, "infoValid", true, "info", info);
        }

        Dictionary<string, object> Member(long slot)
        {
            bool ai = slot != 0;
            var items = J.Map(J.Map(state, "itemPresetOn"), "itemMap");
            AiSeat seat = null;
            if (ai) room.AiSeats.TryGetValue(slot, out seat);
            string rider = !ai ? J.S(J.Get(state, "riderName", "RebirthDriver"))
                : (seat != null ? seat.Name : "AI" + slot);
            string account = ai ? "ai-" + slot : J.S(rankIdentity["accountId"]);
            // 房间成员只带协议需要的三个资料字段；完整登录 profile 里的额外字段
            // 不适合直接塞进席位，历史上因此出现过房间解析后主动断线。
            var avatar = J.M("riderName", rider, "platformProfileName", rider, "platformProfileId", account);
            string kart = J.S(J.Get(items, "Kart", ""));
            string character = J.S(J.Get(items, "Character", ""));
            string costume = J.S(J.Get(items, "Costume", ""));
            if (kart.Length == 0) kart = RaceKart();
            if (seat != null)
            {
                if (!String.IsNullOrEmpty(seat.Kart)) kart = seat.Kart;
                if (!String.IsNullOrEmpty(seat.Character)) character = seat.Character;
                // AI 的外观跟着自己的角色走，绝不能沿用房主的 costume。
                costume = seat.Costume;
            }
            return J.M(
                "accountId", account,
                "profile", avatar, "slot", slot, "isSpectator", room.ObserverMode,
                "joinId", slot + 1, "chId", character,
                "kartId", kart, "costume", costume,
                "state", 1L, "readyState", ai ? 0L : room.ReadyState,
                // CsMember 里的真实字段名是 slotIndex（不是 slot），席位是否被占用、
                // 能否开赛都按它算；lastUpdateTime 缺了会被判成“成员已过期”。
                "slotIndex", slot, "lastUpdateTime", 0L,
                "wheelId", "", "balloonId", "",
                // 客户端靠 bIsAiPlayer 判断这一席是不是 AI；只写 ai 它会当成真人玩家
                // 等网络同步，开赛后一直卡在“等待玩家”。
                "bIsAiPlayer", ai, "crossPlay", false, "ai", ai);
        }

        void Gears(Dictionary<string, object> q, Dictionary<string, object> r)
        {
            string kart = J.S(q["kartItemId"]), t = J.S(q["_type"]);
            var upgrades = J.Map(state, "ownKartsUpgradeInfo");
            J.Need(upgrades.ContainsKey(kart), "该车不在存档里");
            var upgrade = J.Map(upgrades, kart);
            var info = J.Map(upgrade, "gearInfo");
            var previous = J.Map(info, "gearSettings");
            var settings = J.M();
            var input = t == "PqKartGearReset" ? J.M() : J.D(q["gearSettings"]);

            // 客户端按车型/版本会带上本机表里没有的齿轮键名（例如 AutoLongSlideDrift），
            // 以前这里整笔判非法，界面上就只剩一句“保存失败”。现在表外的键原样收录并记一次日志。
            foreach (var pair in input)
            {
                if (GearRules.ContainsKey(pair.Key)) continue;
                settings[pair.Key] = J.Copy(pair.Value);
                lock (unknownGears) if (unknownGears.Add(pair.Key)) log("齿轮表外键名（已原样保存）：" + pair.Key);
            }

            foreach (var pair in GearRules)
            {
                var rule = J.D(pair.Value);
                var allowed = SafeValues(kart, upgrade, pair.Key);
                object before = J.Get(previous, pair.Key, 0), value;
                // 重置只看 tunable：只要这项允许玩家调，就必须能清零。
                // 旧代码额外要求 allowed 非空，而道具车/未解析车型走 SafeValues 会返回空表，
                // 于是四项核心性能齿轮在那些车上怎么点重置都纹丝不动。
                if (t == "PqKartGearReset") value = J.B(rule["tunable"]) ? (object)0L : before;
                else
                {
                    value = J.Get(input, pair.Key, before);
                    try { J.I(value); } catch { value = before; }
                    // 客户端拖到超出该车上限时不再拒绝整笔请求，夹到该车允许的最大档位。
                    if (allowed != null && allowed.Count != 0 && !allowed.Any(v => J.Same(v, value)))
                        value = allowed.Where(v => J.I(v) <= J.I(value)).Select(v => J.I(v)).DefaultIfEmpty(0L).Max();
                    if (!J.B(rule["tunable"])) value = before;
                }
                settings[pair.Key] = value;
            }

            // 预算只做提示（remainGears），不再作为拒绝理由：只要客户端能点出来就必须能存下去。
            long remaining = Math.Max(0, J.I(info["totalGearCount"]) - Spent(kart, upgrade, settings));
            if (t == "PqKartGearReset") info["hadReset"] = 1;
            info["gearSettings"] = settings;
            info["remainGearCount"] = remaining;
            r["_type"] = "Pr" + t.Substring(2);
            r["kartItemId"] = kart;
            r["remainGears"] = remaining;
            r["gearSettings"] = settings;
            // 参考实现在齿轮保存/重置后一定会推这条通知。客户端改装界面刷新的是
            // upgradeInfo（含 gearInfo），只回 PrKartGearSet 的 gearSettings 不够：
            // 界面会拿旧的 upgradeInfo 重绘，表现就是刚加到 5/5 立刻显示回 0/5。
            J.EnsureList(r, "_localNotifications").Add(J.M("_type", "PcKartUpgradeInfo", "kartItemId", kart, "upgradeInfo", J.Copy(upgrade)));
            J.EnsureList(state, "legacyOverBudget").Remove(kart);
        }

        /// <summary>
        /// 使用「熟练度提升券」：把券换成该车的熟练度点数（skillPoint）。
        ///
        /// 客户端进升级界面时，进度条的两端就是 OwnKartUpgradeInfo.skillPoint 与
        /// 该等级需要的点数；只有点数够了，升级按钮才会发 PqKartUpgrade。
        /// 之前这里回了空壳 PrPacket，字段一个都没有，界面就当这次使用失败了，
        /// 所以券数对、按钮也点得动，但等级永远不动。
        /// </summary>
        void UseSkillPointItem(Dictionary<string, object> q, Dictionary<string, object> r)
        {
            string kart = J.S(J.Get(q, "kartItemId", J.Get(q, "kartId", "")));
            if (kart.Length == 0)
                kart = J.S(J.Get(J.Map(J.Map(state, "itemPresetOn"), "itemMap"), "Kart", ""));
            var upgrades = J.Map(state, "ownKartsUpgradeInfo");
            J.Need(kart.Length > 0 && upgrades.ContainsKey(kart), "该车不在存档里");
            var upgrade = J.Map(upgrades, kart);

            string itemId = J.S(J.Get(q, "itemId", J.Get(q, "skillPointItemId", "")));
            long use = J.I(J.Get(q, "useCount", J.Get(q, "itemCount", J.Get(q, "count", 0L))));
            // 客户端实际发的结构是 {"kartItemId":"Kart:xxx","usedItem":{"Consumption:702060003":"16"}}，
            // 里面直接写着要用哪几张、各用多少个（值是字符串）。
            var used = J.D(J.Get(q, "usedItem", J.M()));
            if (used.Count > 0)
            {
                itemId = J.S(used.Keys.First());
                use = J.I(used[itemId]);
            }
            if (use <= 0) use = 1;
            if (use > 1000) use = 1000;
            // 券的面额：7020/7030 这两个系列在本版本都是“熟练度100提升券”。
            long per = itemId.StartsWith("Consumption:7030", StringComparison.Ordinal) ? 100 : 100;
            long added = use * per;

            long now = J.I(J.Get(upgrade, "skillPoint", 0L));
            long left = itemId.Length > 0 ? ConsumeItem(itemId, use) : 0;
            upgrade["skillPoint"] = now + added;
            upgrade["level"] = J.I(J.Get(upgrade, "level", 0L));

            r["_type"] = "PrUseSkillPointItem";
            r["kartItemId"] = kart;
            r["itemId"] = itemId;
            r["useCount"] = use;
            r["remainItemCount"] = left;
            r["skillPoint"] = upgrade["skillPoint"];
            r["addedSkillPoint"] = added;
            r["kartGrade"] = J.Get(upgrade, "grade", 0);
            r["kartLevel"] = J.Get(upgrade, "level", 0);
            // 2026-12-10 16:46 实机回归：上面这批「结果标记」字段加上 PcKartSkillResult
            // 通知会让客户端弹错误后自动退出。已确认本机客户端只注册三种 Pc 通知：
            // PcInventoryUpdated / PcKartBodyParamUpdated / PcKartUpgradeInfo。
            // 先恢复稳定的最小应答 + 两种合法通知；一步弹升级框等拿到成功样本再补，
            // 不再靠猜字段名制造协议。
            J.EnsureList(r, "_localNotifications").Add(J.M("_type", "PcKartUpgradeInfo", "kartItemId", kart, "upgradeInfo", J.Copy(upgrade)));
            if (itemId.Length > 0)
                J.EnsureList(r, "_localNotifications").Add(J.M("_type", "PcInventoryUpdated",
                    "inventoryDataDiff", J.L(J.M("itemId", itemId, "itemDataBefore", J.M("itemCount", left + use), "itemDataAfter", J.M("itemCount", left)))));
            log("使用熟练度券：" + itemId + " x" + use + " → " + kart + " 熟练度 " + now + "→" + upgrade["skillPoint"]);
        }

        /// <summary>把某个物品从库存里扣掉 count 个，返回剩余数量。</summary>
        long ConsumeItem(string id, long count)
        {
            long left = 0;
            foreach (var value in J.D(state["inventory"]).Values)
            {
                var list = J.List(J.D(value), "itemList");
                for (int i = 0; i < list.Count; i++)
                {
                    string text = J.S(list[i]);
                    int comma = text.LastIndexOf(',');
                    if (comma <= 0 || text.Substring(0, comma) != id) continue;
                    long have;
                    if (!long.TryParse(text.Substring(comma + 1), out have)) continue;
                    left = Math.Max(0, have - count);
                    list[i] = id + "," + left;
                }
            }
            return left;
        }

        void Upgrade(Dictionary<string, object> q, Dictionary<string, object> r)
        {
            string kart = J.S(q["kartItemId"]);
            var upgrades = J.Map(state, "ownKartsUpgradeInfo");
            J.Need(upgrades.ContainsKey(kart), "该车不在存档里");
            var upgrade = J.Map(upgrades, kart);
            var rules = J.Map(upgradeRules, "definition");
            var grades = J.Map(upgradeRules, "grades");
            long grade = J.I(upgrade["grade"]), engine = J.I(upgrade["engineType"]);
            J.Need(!J.List(rules, "UnupgradableKart").Contains(kart), "该车不可升级");
            long effective = grade == -1 || grade == 255 ? J.I(J.Map(upgradeVehicles, "baseGrades")[kart]) : grade;
            var row = J.List(rules, "kartUpgradeDefVector").Select(J.D).Single(v => J.I(grades[J.S(v["grade"])]) == effective);
            if (engine == J.I(J.Map(upgradeVehicles, "engines")["N1"]))
            {
                J.Need(effective < J.I(grades[J.S(rules["MaxGrade"])]), "已是最高等级");
                upgrade["grade"] = effective + 1;
                upgrade["level"] = 0;
            }
            else if (engine == J.I(J.Map(upgradeVehicles, "engines")["A2"]))
            {
                var custom = J.D(J.Get(J.Map(upgradeVehicles, "maxLevels"), kart, J.M()));
                long max = J.I(J.Get(custom, effective.ToString(), Math.Min(J.I(row["maxLevel"]), J.List(J.Map(row, "upgradeInfo"), "levelGearCountVector").Count)));
                long level = J.I(upgrade["level"]);
                J.Need(level >= 0 && level < max, "已是最高强化等级");
                upgrade["level"] = level + 1;
            }
            else throw new ArgumentException("未知引擎类型");

            r["_type"] = "PrKartUpgrade";
            r["kartGrade"] = upgrade["grade"];
            r["kartLevel"] = upgrade["level"];
            J.EnsureList(r, "_localNotifications").Add(J.M("_type", "PcKartUpgradeInfo", "kartItemId", kart, "upgradeInfo", J.Copy(upgrade)));
        }

        void RaceResult(Dictionary<string, object> q, Dictionary<string, object> r)
        {
            var value = J.D(J.Copy(q["timeAttack"]));
            r["_type"] = "PrTimeAttackUpdate";
            if (!J.Same(q["status"], 0) || J.Truth(J.Get(q, "bCheat", false))) { r["isUpdated"] = false; r["gameId"] = q["gameId"]; return; }
            var race = J.Get(state, "activeRace") as Dictionary<string, object>;
            J.Need(race != null && J.Same(q["gameId"], race["gameId"]) && J.Same(value["trackId"], race["trackId"]), "成绩与当前比赛不匹配");
            long time = J.I(value["recordTime"]);
            J.Need(time > 0, "成绩时间非法");
            string track = J.S(value["trackId"]);
            var records = J.EnsureMap(state, "records");
            bool updated = false;
            if (!records.ContainsKey(track) || time < J.I(J.Map(records, track)["lapTime"]))
            {
                var upgrade = J.Map(race, "upgrade");
                string kart = J.S(J.Map(J.Map(race, "itemPresetOn"), "itemMap")["Kart"]);
                records[track] = J.M("trackId", track, "lapTime", time, "mileage", value["recordMileage"], "kartId", kart,
                    "kartLevel", upgrade["level"], "kartGrade", upgrade["grade"], "beginnerFlag", J.Get(race, "beginnerFlag", 0),
                    "replayPath", "", "version", 0, "updateDate", J.Now(),
                    "preview", J.M("itemPresetOn", race["itemPresetOn"], "itemEquipmentOn", race["itemEquipmentOn"]),
                    "emblemId", J.Get(state, "emblemItemIdOn", ""));
                J.EnsureMap(state, "recordUpgrades")[track] = J.Copy(upgrade);
                state["rankVersion"] = J.I(J.Get(state, "rankVersion", 1)) % 2147483647 + 1;
                updated = true;
            }
            r["timeAttack"] = value;
            r["isUpdated"] = updated;
            r["gameId"] = q["gameId"];
            r["dataStoreLink"] = J.M("url", "", "verb", "", "headers", J.M(), "body", "", "valueIndex", J.L(), "metadata", "");
            // 结算：跑完一局才给经验/卢币（放弃 status=2 在上面就 return 了）。
            // 只有客户端公开过的 PcInventoryUpdated 可以拿来“发东西”，等级数字本身不改协议字段。
            var reward = AwardRace(updated);
            AddPlayLucci(reward.LucciGained);
            var fresh = J.L();
            if (reward.Diff.Count > 0)
                fresh.Add(J.M("_type", "PcInventoryUpdated", "inventoryDataDiff", reward.Diff));
            // 等级：客户端只认推送包 PcLevelUpdated 的 level 字段（内存指纹实证），
            // 光在 PrUserInfo 里写 level 页面上永远是 LV1。
            fresh.Add(J.M("_type", "PcLevelUpdated", "level", (long)reward.LevelAfter));
            // 本周赛车获得的卢币额度（不是余额）：客户端拿它跟每周上限比，
// 顶到上限就让成绩界面显示「+0 Lucci」并写 0%，这才是之前结算恒为 +0 的真原因。
            fresh.Add(J.M("_type", "PcPlayLucciUpdated", "playLucci", PlayLucci()));
            foreach (object notice in fresh) J.EnsureList(r, "_localNotifications").Add(notice);
            // 成绩界面还没退出去的时候推送会被吞，等回到大厅再补一遍。
            Gateway.PushLater(2500, fresh);
            // 结算界面右侧「+N Lucci」是客户端自己按本周额度算的：应答里塞奖励字段没用，
            // 要看 PlayLucci() 有没有顶到上限（顶到就显示 +0），所以这里只推真实额度。
        }

        // ---------- 车手等级 / 计时赛奖励 ----------
        bool EnsureRider()
        {
            bool dirty = false;
            if (!state.ContainsKey("riderLevel") || J.I(J.Get(state, "riderLevel", 0L)) < 1L) { state["riderLevel"] = 1L; dirty = true; }
            if (!state.ContainsKey("riderExp")) { state["riderExp"] = 0L; dirty = true; }
            if (!state.ContainsKey("riderLevelClaimed")) { state["riderLevelClaimed"] = J.L(); dirty = true; }
            return dirty;
        }

        public int RiderLevelValue { get { EnsureRider(); return (int)J.I(J.Get(state, "riderLevel", 1L)); } }
        public long RiderExpValue { get { EnsureRider(); return J.I(J.Get(state, "riderExp", 0L)); } }

        /// <summary>
        /// 本周通过赛车获得的卢币。客户端拿它跟本周上限比，顶到上限就让成绩界面显示
        /// 「+0 Lucci」——这也是我们之前把余额直接设成 50000 之后结算永远 +0 的原因。
        /// 每周四重置（跟游戏内的重置日一致）。
        /// </summary>
        public long PlayLucci()
        {
            string week = WeekKey(DateTime.Now);
            if (!J.Same(J.Get(state, "playLucciWeek", ""), week))
            {
                state["playLucciWeek"] = week;
                state["playLucci"] = 0L;
                Save();
            }
            return J.I(J.Get(state, "playLucci", 0L));
        }

        /// <summary>本周赛车获得的卢币记一笔（顶到上限后客户端自己会显示 0%，我们照实累加）。</summary>
        void AddPlayLucci(long gain)
        {
            if (gain <= 0) return;
            long now = PlayLucci() + gain;
            state["playLucci"] = now;
            Save();
        }

        /// <summary>把日期归到「最近一个周四」所在的周，作为周额度的时间键。</summary>
        static string WeekKey(DateTime now)
        {
            int back = ((int)now.DayOfWeek - (int)DayOfWeek.Thursday + 7) % 7;
            return now.Date.AddDays(-back).ToString("yyyy-MM-dd");
        }

        /// <summary>直接写等级/经验（给调试命令用）：等级按真实曲线重新换算，不信任传进来的等级。</summary>
        public void SetRiderProgress(int level, long exp)
        {
            if (exp < 0) exp = 0;
            long maxExp = RiderLevel.AccumExp(RiderLevel.MaxLevel);
            if (exp > maxExp) exp = maxExp;
            state["riderExp"] = exp;
            state["riderLevel"] = (long)RiderLevel.LevelForExp(exp);
            Save();
        }

        /// <summary>背包里某件物品的持有量（不存在算 0）。</summary>
        public long ItemCount(string itemId)
        {
            var inventory = J.D(state["inventory"]);
            foreach (object value in inventory.Values)
                foreach (object entry in J.List(J.D(value), "itemList"))
                {
                    string text = J.S(entry);
                    int comma = text.LastIndexOf(',');
                    if (comma > 0 && String.Equals(text.Substring(0, comma), itemId, StringComparison.Ordinal))
                    {
                        long count;
                        return long.TryParse(text.Substring(comma + 1), out count) ? count : 0L;
                    }
                }
            return 0L;
        }

        Dictionary<string, object> BagFor(string itemId)
        {
            var inventory = J.EnsureMap(state, "inventory");
            // 货币单独一个包；其余物品都进主包（登录时下发的增量同样是跨包平铺的）。
            string bag = itemId.StartsWith("Cash:", StringComparison.Ordinal) ? "inventoryDataCash" : "inventoryData";
            return J.EnsureMap(inventory, bag);
        }

        /// <summary>把某件物品的数量直接写成 count（不存在就新建）。</summary>
        void SetItemCount(Dictionary<string, object> target, string itemId, long count)
        {
            var inventory = J.EnsureMap(target, "inventory");
            string bagName = itemId.StartsWith("Cash:", StringComparison.Ordinal) ? "inventoryDataCash" : "inventoryData";
            var list = J.EnsureList(J.EnsureMap(inventory, bagName), "itemList");
            for (int i = 0; i < list.Count; i++)
            {
                string text = J.S(list[i]);
                int comma = text.LastIndexOf(',');
                if (comma < 1 || !String.Equals(text.Substring(0, comma), itemId, StringComparison.Ordinal)) continue;
                list[i] = itemId + "," + count.ToString(CultureInfo.InvariantCulture);
                return;
            }
            list.Add(itemId + "," + count.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// 全解锁：把 assets/data/all-item-ids.json 里的每件物品补进背包（已持有的跳过）。
        /// 这个表是从 client 的 KtItemTableAll 里导出的全部可持有物品：车辆、人物、服装、
        /// 动作、表情、贴纸、以及「标志」Stat:602xxxxxx。分包沿用真服模板的规矩：
        /// 人物/服装在 inventoryDataInitial，其余在主包 inventoryData。
        /// </summary>
        int UnlockEverything(Dictionary<string, object> target)
        {
            var ids = J.A(J.Get(Bundle.Data("all-item-ids"), "ids", J.L()));
            var inventory = J.EnsureMap(target, "inventory");
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (object value in inventory.Values)
                foreach (object entry in J.List(J.D(value), "itemList"))
                {
                    string text = J.S(entry);
                    int comma = text.LastIndexOf(',');
                    present.Add(comma > 0 ? text.Substring(0, comma) : text);
                }
            int added = 0;
            foreach (object value in ids)
            {
                string id = J.S(value);
                if (id.Length == 0 || present.Contains(id)) continue;
                string bag = id.StartsWith("Character:", StringComparison.Ordinal) || id.StartsWith("Costume:", StringComparison.Ordinal)
                    ? "inventoryDataInitial"
                    : "inventoryData";
                J.EnsureList(J.EnsureMap(inventory, bag), "itemList").Add(id + ",1");
                present.Add(id);
                added++;
            }
            return added;
        }

        /// <summary>
        /// 客户端本地化表里的全部成就 id（Game.locres：Achievement_Name_&lt;id&gt;）。
        /// 1097 条，标题/说明都在客户端，服务端只需要按 id 给进度。
        /// </summary>
        static List<long> achievementIdCache;

        static List<long> AchievementIds()
        {
            if (achievementIdCache != null) return achievementIdCache;
            achievementIdCache = new List<long>();
            foreach (object value in J.A(J.Get(Bundle.Data("achievement-ids"), "ids", J.L())))
                achievementIdCache.Add(J.I(value));
            return achievementIdCache;
        }

        /// <summary>取列表的前 count 条（不足就全给），探测应答字段名时用。</summary>
        static List<long> Slice(List<long> ids, int from, int count)
        {
            if (from >= ids.Count) return new List<long>();
            return ids.GetRange(from, Math.Min(count, ids.Count - from));
        }

        /// <summary>
        /// 成就在「进度」页里的条目，字段对应 KtAchievementInfo（内存取证确认）。
        /// marker 会写进 progressCurrentCount / progressMaxCount —— 这是个"指纹"数字：
        /// 客户端只要真把这条列表解析进了结构体，这个 int32 就会出现在游戏进程内存里，
        /// 我们就能用它判定"哪一次探测的字段名是真的"，不需要用户盯着页面看。
        /// </summary>
        static List<object> AchievementRows(List<long> ids, long marker)
        {
            var rows = J.L();
            string date = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            foreach (long id in ids)
                rows.Add(J.M(
                    "achievementId", id,
                    "category", 1L + (id % 6L),
                    "grade", 1L + (id % 3L),
                    "progressCurrentCount", marker,
                    "progressMaxCount", marker,
                    "achievedUserRatio", 50L,
                    "achieveDate", date,
                    "achievedDate", date));
            return rows;
        }

        /// <summary>
        /// 已经全解锁的全部「标志」物品 id（Stat:602xxxxxx / Stat:601xxxxxx），
        /// 简介页的标志列表和 PrUserInfo 里的 emblemList 都用它。
        /// </summary>
        List<object> EmblemIds()
        {
            var list = J.L();
            foreach (object value in J.A(J.Get(Bundle.Data("all-item-ids"), "ids", J.L())))
            {
                string id = J.S(value);
                if (id.StartsWith("Stat:", StringComparison.Ordinal)) list.Add(id);
            }
            return list;
        }

        /// <summary>
        /// 给物品加数量并记录一条 PcInventoryUpdated 差分。
        /// 客户端数量字段是有符号 32 位，已到顶就原样跳过（返回 false）——不要给它 2147483648。
        /// </summary>
        bool GrantItem(string itemId, long count, List<object> diff)
        {
            if (count <= 0 || String.IsNullOrEmpty(itemId)) return false;
            var list = J.EnsureList(BagFor(itemId), "itemList");
            for (int i = 0; i < list.Count; i++)
            {
                string text = J.S(list[i]);
                int comma = text.LastIndexOf(',');
                if (comma < 1 || !String.Equals(text.Substring(0, comma), itemId, StringComparison.Ordinal)) continue;
                long have;
                if (!long.TryParse(text.Substring(comma + 1), out have)) have = 0L;
                if (have >= RiderLevel.CountCap) return false;
                long next = Math.Min(RiderLevel.CountCap, have + count);
                list[i] = itemId + "," + next.ToString(CultureInfo.InvariantCulture);
                diff.Add(J.M("itemId", itemId, "itemDataBefore", J.M("itemCount", have),
                    "itemDataAfter", J.M("itemCount", next)));
                return true;
            }
            long fresh = Math.Min(RiderLevel.CountCap, count);
            list.Add(itemId + "," + fresh.ToString(CultureInfo.InvariantCulture));
            diff.Add(J.M("itemId", itemId, "itemDataBefore", J.M("itemCount", 0),
                "itemDataAfter", J.M("itemCount", fresh)));
            return true;
        }

        /// <summary>
        /// 一局结束后的经验/卢币结算：加经验 → 按真实曲线换算等级 → 补发这期间跨过的里程碑奖励 →
        /// 加卢币。返回的东西全部走 PcInventoryUpdated 差分下发（客户端唯一认的发物品通道）。
        /// </summary>
        public RaceReward AwardRace(bool newRecord)
        {
            long gain = RiderLevel.ExpPerRace + (newRecord ? RiderLevel.ExpRecordBonus : 0L);
            long lucci = RiderLevel.LucciPerRace + (newRecord ? RiderLevel.LucciRecordBonus : 0L);
            return Settle(gain, lucci);
        }

        /// <summary>
        /// 结算核心：加经验 → 按真实曲线换算等级 → 补发这期间跨过的里程碑奖励 → 加卢币。
        /// </summary>
        public RaceReward Settle(long gain, long lucciGain)
        {
            EnsureRider();
            var reward = new RaceReward();
            int before = (int)J.I(J.Get(state, "riderLevel", 1L));
            long exp = J.I(J.Get(state, "riderExp", 0L));
            // 满级后经验不再增长，避免存档里堆出一个跟等级对不上的天文数字。
            if (before < RiderLevel.MaxLevel) exp += gain;
            else gain = 0;
            long maxExp = RiderLevel.AccumExp(RiderLevel.MaxLevel);
            if (exp > maxExp) exp = maxExp;
            int after = RiderLevel.LevelForExp(exp);
            state["riderExp"] = exp;
            state["riderLevel"] = (long)after;
            reward.ExpGained = gain;
            reward.ExpTotal = exp;
            reward.LevelBefore = before;
            reward.LevelAfter = after;

            var claimed = J.EnsureList(state, "riderLevelClaimed");
            foreach (int level in RiderLevel.LevelsBetween(before, after))
            {
                if (claimed.Any(v => J.I(v) == level)) continue;
                var items = RiderLevel.RewardItems(level);
                var granted = J.L();
                foreach (object entry in items)
                {
                    var item = J.D(entry);
                    string itemId = J.S(J.Get(item, "itemId", ""));
                    long count = J.I(J.Get(item, "count", 1L));
                    if (GrantItem(itemId, count, reward.Diff)) granted.Add(J.Copy(item));
                }
                claimed.Add((long)level);
                reward.LevelUps.Add(J.M("level", level, "items", granted));
            }

            reward.LucciGained = lucciGain;
            long lucciBefore = ItemCount(RiderLevel.LucciItemId);
            reward.LucciVisible = GrantItem(RiderLevel.LucciItemId, reward.LucciGained, reward.Diff);
            if (!reward.LucciVisible && reward.LucciGained > 0)
                log("卢币已在上限 " + lucciBefore + "，本局 " + reward.LucciGained + " 没加进去（--level lucci 可改成合理起始值）");

            Save();
            log("结算：+" + gain + " 经验 → " + after + " 级（" + (exp - RiderLevel.AccumExp(after)) + "/"
                + Math.Max(0, RiderLevel.ExpToNext(after, exp) + (exp - RiderLevel.AccumExp(after))) + "），+"
                + reward.LucciGained + " 卢币" + (reward.LevelUps.Count > 0 ? "，升级奖励 " + reward.LevelUps.Count + " 档" : ""));
            return reward;
        }

        /// <summary>给界面/CLI 看的等级快照。</summary>
        public Dictionary<string, object> RiderInfo()
        {
            int level = RiderLevelValue;
            long exp = RiderExpValue;
            long floor = RiderLevel.AccumExp(level);
            long next = level < RiderLevel.MaxLevel ? RiderLevel.AccumExp(level + 1) : floor;
            return J.M("level", (long)level, "exp", exp, "maxLevel", (long)RiderLevel.MaxLevel,
                "levelExp", exp - floor, "levelSpan", next - floor, "expToNext", RiderLevel.ExpToNext(level, exp),
                "lucci", ItemCount(RiderLevel.LucciItemId),
                "levelUpRewardLevels", RiderLevel.RewardLevels().Select(v => (object)(long)v).ToList());
        }

        /// <summary>
        /// 把卢币改写成一个合理起始值。登录模板里三项货币都是 2147483647（解锁全量的副作用），
        /// 那样任何奖励都加不进去；这一步只动卢币本身，属于“解锁全量语义”的变更，必须由玩家确认后再跑。
        /// </summary>
        public Dictionary<string, object> LucciReset(long value)
        {
            J.Need(value >= 0 && value <= RiderLevel.CountCap, "卢币值非法");
            var diff = new List<object>();
            long before = ItemCount(RiderLevel.LucciItemId);
            var list = J.EnsureList(BagFor(RiderLevel.LucciItemId), "itemList");
            bool found = false;
            for (int i = 0; i < list.Count; i++)
            {
                string text = J.S(list[i]);
                int comma = text.LastIndexOf(',');
                if (comma < 1 || !String.Equals(text.Substring(0, comma), RiderLevel.LucciItemId, StringComparison.Ordinal)) continue;
                list[i] = RiderLevel.LucciItemId + "," + value.ToString(CultureInfo.InvariantCulture);
                found = true;
                break;
            }
            if (!found) list.Add(RiderLevel.LucciItemId + "," + value.ToString(CultureInfo.InvariantCulture));
            diff.Add(J.M("itemId", RiderLevel.LucciItemId, "itemDataBefore", J.M("itemCount", before),
                "itemDataAfter", J.M("itemCount", value)));
            Save();
            log("卢币已改写：" + before + " → " + value);
            return J.M("before", before, "after", value, "inventoryDataDiff", diff);
        }

        void Project(Dictionary<string, object> q, Dictionary<string, object> r)
        {
            switch (J.S(q["_type"]))
            {
                case "PqLogin":
                    foreach (string key in LoginFields) if (state.ContainsKey(key)) r[key] = J.Copy(state[key]);
                    if (state.ContainsKey("riderName")) J.EnsureMap(r, "profile")["riderName"] = state["riderName"];
                    break;
                case "PqInventory":
                    J.Put(r, Stock());
                    break;
                case "PqUserInfo":
                case "PqMyInfo":
                    {
                        // 「简介 / 个人信息」页。两条请求（PqUserInfo→PrUserInfo、PqMyInfo→PrMyInfo）
                        // 共用同一份用户数据：等级 / 经验 / 三种货币 / 已解锁标志。
                        // 字段名按真服抓包里确实出现过的写法给（riderName、level、prevExp、nextExp、
                        // lucci、emblemItemIdOn），同义键多给几个别名——客户端只认自己那份，多余的忽略。
                        long level = J.I(J.Get(state, "riderLevel", 1L));
                        long exp = J.I(J.Get(state, "riderExp", 0L));
                        long nextExp = RiderLevel.AccumExp((int)Math.Min((long)RiderLevel.MaxLevel, level + 1));
                        long lucci = ItemCount(RiderLevel.LucciItemId);
                        long kcoin = ItemCount(RiderLevel.KcoinItemId);
                        long mileage = ItemCount(RiderLevel.MileageItemId);
                        string name = J.S(J.Get(state, "riderName", ""));
                        string emblem = J.S(J.Get(state, "emblemItemIdOn", ""));
                        var body = J.M(
                            "riderName", name, "name", name,
                            "level", level, "riderLevel", level, "userLevel", level,
                            "exp", exp, "expPoint", exp, "riderExp", exp,
                            "prevExp", RiderLevel.AccumExp((int)Math.Max(1L, level)),
                            "nextExp", nextExp, "premiumExp", nextExp, "bonusExp", 0L,
                            "lucci", lucci, "lucciCount", lucci, "LucciCount", lucci,
                            // 客户端拿 playLucci 算「本周赛车还能拿多少卢币」，撑爆上限就显示 +0。
                            "playLucci", PlayLucci(),
                            "kcoin", kcoin, "kcoinCount", kcoin, "KcoinCount", kcoin,
                            "mileage", mileage, "mileageCount", mileage, "MileageCount", mileage,
                            "emblemItemIdOn", emblem, "userEmblemId", emblem,
                            "emblemList", EmblemIds(), "emblemItemIds", EmblemIds(),
                            "emblemIdList", EmblemIds(), "emblemItemIdList", EmblemIds(),
                            "tagList", J.L(),
                            "profile", J.M("riderName", name, "emblemId", emblem));
                        J.Put(r, body);
                        r["userInfo"] = J.Copy(body);
                        break;
                    }
                case "PqGetAchievementInfo":
                    {
                        // 「进度（成就）」页。客户端本地化表里有 1097 条成就定义
                        // （Game.locres 的 Achievement_Name_<id> / Achievement_Desc_<id>），
                        // 标题与说明都在本地，服务端只负责给“进度”。
                        // 条目字段来自内存里挖到的 KtAchievementInfo 结构：
                        //   achievementId / category / grade / progressCurrentCount /
                        //   progressMaxCount / achievedUserRatio / achieveDate
                        // 但“装列表的字段名”没有样本（真服没抓到 PrGetAchievementInfo），
                        // 所以一次试一批候选键，每个键给不同的条数——页面上显示的
                        // “成就达成个数”对应哪个数字，就说明哪个键是真的。
                        var ids = AchievementIds();
                        // 真字段名：infos（内存指纹法确认——只有这个名字被客户端解析成了 KtAchievementInfo 数组，
                        // 其余 achievementList/achievementInfos/list/data 等 13 个候选全部被忽略）。
                        r["infos"] = AchievementRows(ids, 1L);
                        long points = ids.Count * 10L;
                        J.Put(r, J.M("achievementPoint", points, "achievePoint", points,
                            "achievementCount", (long)ids.Count, "completeCount", (long)ids.Count));
                        log("进度页：下发 " + ids.Count + " 条成就（infos）");
                        break;
                    }
                case "PqTimeAttackGetTracks":
                    {
                        var records = J.Map(state, "records");
                        r["_type"] = "PrTimeAttackGetTracks";
                        r["trackList"] = tracks.Select(v => (object)J.M("trackId", v, "count", records.ContainsKey(J.S(v)) ? 1 : 0)).ToList();
                        break;
                    }
                case "PqTimeAttackGetRecords":
                    r["records"] = J.Map(state, "records").ToDictionary(p => p.Key, p => (object)J.Copy(p.Value));
                    break;
                case "PqTimeAttackGetRankVersion":
                    r["_type"] = "PrTimeAttackGetRankVersion";
                    r["version"] = J.Get(state, "rankVersion", 1);
                    break;
                case "PqTimeAttackGetRankers":
                    {
                        string track = J.S(q["trackId"]);
                        var records = J.Map(state, "records");
                        var rows = J.L();
                        var mine = J.L();
                        if (records.ContainsKey(track))
                        {
                            var record = J.D(J.Copy(records[track]));
                            mine.Add(record);
                            var row = J.D(J.Copy(rankIdentity));
                            J.Put(row, J.M("rank", 1, "riderName", J.Get(state, "riderName", ""), "lapTime", record["lapTime"],
                                "preview", J.Copy(record["preview"]), "kartLevel", record["kartLevel"], "kartGrade", record["kartGrade"],
                                "emblemItemIdOn", J.Get(record, "emblemId", ""), "replayPath", ""));
                            var upgrades = J.Get(state, "recordUpgrades") as Dictionary<string, object>;
                            if (upgrades != null && upgrades.ContainsKey(track)) row["kartUpgradeInfo"] = J.Copy(upgrades[track]);
                            rows.Add(row);
                        }
                        J.Put(r, J.M("_type", "PrTimeAttackGetRankers", "trackId", track, "myRank", mine.Count,
                            "myRecord", mine, "totalRank", rows, "platformRank", J.Copy(rows), "countryRank", J.Copy(rows)));
                        break;
                    }
                case "PqCustomPresetList":
                    J.Put(r, J.D(J.Copy(state["customPresets"])));
                    break;
                case "PqGetCommunicationFavorites":
                    r["_type"] = "PrGetCommunicationFavorites";
                    J.Put(r, J.D(J.Copy(J.Get(state, "communicationFavorites", J.M("emoticonIds", J.L(), "emotionIds", J.L(), "quickChatIds", J.L())))));
                    break;
            }
        }

        // ---------- UI 用：设置玩家名 / 读存档字段 ----------
        public string RiderName { get { return J.S(J.Get(state, "riderName", "")); } }

        /// <summary>
        /// 还没有车手名 → 认证阶段告诉客户端 bChangeName=true，
        /// 它就会在进大厅前弹出起名界面（并带 PqCheckString 查重）。
        /// 名字一旦存下就不再弹，之后一直用这个名字。
        /// </summary>
        public bool NeedRiderName { get { return String.IsNullOrWhiteSpace(RiderName); } }

        public void SetRiderName(string name)
        {
            J.Need(!String.IsNullOrWhiteSpace(name) && name.Length <= 64, "名字不合法");
            state["riderName"] = name;
            Save();
        }

        public Dictionary<string, object> OptionSetting { get { return J.D(J.Copy(J.Get(state, "optionSetting", J.M()))); } }
    }

    /// <summary>一局结算的结果（日志/自测/界面共用）。</summary>
    sealed class RaceReward
    {
        public long ExpGained;
        public long ExpTotal;
        public int LevelBefore;
        public int LevelAfter;
        public long LucciGained;
        /// <summary>卢币有没有真的写进背包（存档里已是 2147483647 时为 false）。</summary>
        public bool LucciVisible;
        /// <summary>本局跨过的里程碑：[{level, items}]。</summary>
        public List<object> LevelUps = new List<object>();
        /// <summary>PcInventoryUpdated.inventoryDataDiff。</summary>
        public List<object> Diff = new List<object>();
        public bool LeveledUp { get { return LevelAfter > LevelBefore; } }
    }
}

