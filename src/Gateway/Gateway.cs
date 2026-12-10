using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Rebirth
{
    /// <summary>
    /// 本地游戏服务端：一个 TCP 端口同时承担 WebSocket 协议与资源上传/下载，
    /// 另开一个 UDP 端口回显 ping 数据报（客户端不发这个会提示网络环境异常）。
    /// 端口全部动态分配，避免和加速器/其他软件抢固定端口。
    /// </summary>
    sealed class Gateway : IDisposable
    {
        readonly Profile profile;
        readonly Dictionary<string, object> templates;
        readonly Log log;
        readonly TcpListener listener;
        readonly UdpClient ping;
        int pingOdd;
        int pings;
        int connections;
        [ThreadStatic] static string pending;
        readonly List<TcpClient> clients = new List<TcpClient>();
        static readonly HashSet<string> DynSeen = new HashSet<string>();
        volatile bool stopped;

        public volatile bool LoginComplete;
        public int LoginCount { get; private set; }
        public string LastRequest { get; private set; }

        /// <summary>
        /// 客户端进程句柄：启动器拉起游戏后交过来。频道物理参数只能从客户端自己的代码段读取，
        /// 所以这里必须拿到真实进程。
        /// </summary>
        public Process GameProcess { get; set; }
        string channelJson;
        bool channelTried;

        /// <summary>
        /// 登录应答里的 sharedValue，客户端用它派生车速包的 AES 密钥/IV。
        /// 登录时从应答里取一次；取不到就沿用模板里的值。
        /// </summary>
        string sharedValue;
        bool sharedResolved;
        int bodyPushes;

        /// <summary>频道物理参数是否已成功从客户端本体读出（进赛道的必要条件）。</summary>
        public bool ChannelReady { get { return channelJson != null; } }

        /// <summary>重新拉起客户端时要清掉上一次的登录标记，否则界面会误判成“已经在大厅”。</summary>
        public void ResetLogin() { LoginComplete = false; }

        // 本地会话身份：必须与启动参数 -logintoken 完全一致。
        // Steam 客户端的账号车身解密路径只对 LocalQA 开发账号启用；参考宿主在
        // 生成 PcKartBodyParamUpdated 前也强制校验 accountId == LocalQA。
        // 这里若沿用 Rebirth，登录/比赛都能进，但车身包会被客户端忽略。
        public const string Account = "LocalQA";

        /// <summary>
        /// 客户端自带的本地开发入口：原版 DefaultGame.ini 里的
        /// +ServerAddrs=(Name="Local",Addr="127.0.0.1",Port=10206,HttpUrl="ws://127.0.0.1:10207")
        /// 用 -Server:Local 启动就会连这个端口，不需要任何外部补丁包。
        /// </summary>
        public const int LocalPort = 10207;

        public int Port { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }
        public int PingPort { get { return ((IPEndPoint)ping.Client.LocalEndPoint).Port; } }
        public string BaseUrl { get { return "http://127.0.0.1:" + Port; } }

        public Gateway(Profile store, Log logger, int fixedPort = 0)
        {
            profile = store; log = logger; templates = Bundle.Templates();
            listener = new TcpListener(IPAddress.Loopback, fixedPort);
            ping = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            try { listener.Start(32); }
            catch { ping.Close(); throw; }
            ThreadPool.QueueUserWorkItem(delegate { AcceptLoop(); });
            ThreadPool.QueueUserWorkItem(delegate { PingLoop(); });
            log.Write("服务端就绪：ws=" + Port + " ping=" + PingPort + (fixedPort > 0 ? "（固定端口）" : ""));
            RaceBody.Note = log.Write;
            try { log.Write(RaceBody.SelfTest(SharedValue())); }
            catch (Exception e) { log.Write("车速包自检失败：" + e.Message); }
        }

        void PingLoop()
        {
            while (!stopped)
            {
                try
                {
                    var peer = new IPEndPoint(IPAddress.Any, 0);
                    byte[] data = ping.Receive(ref peer);
                    // 只接受本机回环的探测包。客户端用 pingServers 里的地址做健康检查，
                    // 一旦回显不上就会被判定为“与服务器断开连接”，所以尺寸放宽、记录异常尺寸。
                    if (peer.Address.Equals(IPAddress.Loopback))
                    {
                        pings++;
                        if (pings <= 3) log.Write("ping 收到 " + data.Length + " 字节，已回显（第 " + pings + " 个）");
                        if (data.Length != 92 && pingOdd < 5) { pingOdd++; log.Write("ping 包长度异常：" + data.Length + " 字节"); }
                        ping.Send(data, data.Length, peer);
                    }
                }
                catch (SocketException) { if (!stopped) log.Write("ping 接收异常"); }
                catch (ObjectDisposedException) { return; }
            }
        }

        void AcceptLoop()
        {
            while (!stopped)
            {
                try
                {
                    TcpClient client = listener.AcceptTcpClient();
                    lock (clients) clients.Add(client);
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try { Handle(client.GetStream()); }
                        catch (EndOfStreamException) { if (!stopped) log.Write("客户端断开（最后请求：" + (pending ?? "-") + "）"); }
                        catch (Exception e) { if (!stopped) log.Write("连接中断（最后请求：" + (pending ?? "-") + "）：" + e.GetType().Name + " " + e.Message); }
                        finally { Graceful(client); lock (clients) clients.Remove(client); }
                    });
                }
                catch (SocketException) { if (!stopped) log.Write("accept 失败"); }
                catch (ObjectDisposedException) { return; }
            }
        }

        static void Graceful(TcpClient client)
        {
            try
            {
                client.Client.Shutdown(SocketShutdown.Send);
                var stream = client.GetStream();
                stream.ReadTimeout = 200;
                var discard = new byte[4096];
                int remaining = 65536;
                while (remaining > 0)
                {
                    int n = stream.Read(discard, 0, Math.Min(discard.Length, remaining));
                    if (n == 0) break;
                    remaining -= n;
                }
            }
            catch (IOException) { } catch (SocketException) { } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
            finally { try { client.Close(); } catch { } }
        }

        static byte[] Exact(Stream stream, int size)
        {
            var data = new byte[size];
            int offset = 0;
            while (offset < size)
            {
                int n = stream.Read(data, offset, size - offset);
                if (n == 0) throw new EndOfStreamException();
                offset += n;
            }
            return data;
        }

        static void Frame(Stream stream, int op, byte[] data)
        {
            using (var header = new MemoryStream())
            {
                header.WriteByte((byte)(128 | op));
                if (data.Length < 126) header.WriteByte((byte)data.Length);
                else
                {
                    header.WriteByte((byte)(data.Length <= 65535 ? 126 : 127));
                    byte[] length = data.Length <= 65535 ? BitConverter.GetBytes((ushort)data.Length) : BitConverter.GetBytes((ulong)data.Length);
                    Array.Reverse(length);
                    header.Write(length, 0, length.Length);
                }
                stream.Write(header.ToArray(), 0, (int)header.Length);
                stream.Write(data, 0, data.Length);
            }
        }

        static readonly object sendLock = new object();

        static void Send(Stream stream, object message, bool plain)
        {
            string text = plain ? J.Write(message) : Codec.Encode(J.Write(message));
            // 必须用 UTF-8：应答里含中文（角色名、物品名、聊天），ASCII 会把它们变成 '?'
            // 调试口是另一个线程推送，整帧加锁，避免两帧字节交错。
            lock (sendLock) Frame(stream, 1, Encoding.UTF8.GetBytes(text));
        }

        static void Http(Stream stream, int status, byte[] data = null, int? size = null, string contentType = "application/octet-stream")
        {
            data = data ?? new byte[0];
            string reason;
            switch (status)
            {
                case 200: reason = "OK"; break;
                case 404: reason = "Not Found"; break;
                case 405: reason = "Method Not Allowed"; break;
                case 409: reason = "Conflict"; break;
                case 411: reason = "Length Required"; break;
                case 413: reason = "Content Too Large"; break;
                default: reason = "Bad Request"; break;
            }
            string head = "HTTP/1.1 " + status + " " + reason + "\r\nContent-Type: " + contentType
                + "\r\nContent-Length: " + (size ?? data.Length) + "\r\nConnection: close\r\n\r\n";
            byte[] headBytes = Encoding.ASCII.GetBytes(head);
            stream.Write(headBytes, 0, headBytes.Length);
            stream.Write(data, 0, data.Length);
        }

        void Handle(NetworkStream stream)
        {
            int cid = Interlocked.Increment(ref connections);
            pending = "";
            stream.ReadTimeout = 10000;
            string head;
            using (var buffer = new MemoryStream())
            {
                int match = 0;
                byte[] end = Encoding.ASCII.GetBytes("\r\n\r\n");
                while (match < 4)
                {
                    int b = stream.ReadByte();
                    if (b < 0) return;
                    buffer.WriteByte((byte)b);
                    match = b == end[match] ? match + 1 : (b == 13 ? 1 : 0);
                    if (buffer.Length > 16384) { Http(stream, 400); return; }
                }
                head = Encoding.ASCII.GetString(buffer.ToArray());
            }

            string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] request = lines[0].Split(' ');
            if (request.Length != 3) { Http(stream, 400); return; }

            var headers = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in lines.Skip(1).Where(v => v.Length > 0))
            {
                int i = line.IndexOf(':');
                if (i <= 0) { Http(stream, 400); return; }
                string key = line.Substring(0, i).Trim(), value = line.Substring(i + 1).Trim();
                if (!headers.ContainsKey(key)) headers[key] = new List<string>();
                headers[key].Add(value);
            }

            string path = request[1].Split('?')[0];
            if (path.StartsWith("/local-assets/", StringComparison.Ordinal)) { ServeAsset(stream, request[0], path.Substring(14), headers); return; }
            if (path.StartsWith("/trialtower/", StringComparison.Ordinal)) { ServeTrialTower(stream, request[0], path.Substring(12)); return; }
            // 调试口：房间界面卡住时，游戏不重启也能把 Dump 直接推到客户端上逐项试。
            if (path.StartsWith("/debug/", StringComparison.Ordinal)) { ServeDebug(stream, path.Substring(7), request[1]); return; }

            List<string> upgrade;
            if (!headers.TryGetValue("Upgrade", out upgrade) || !upgrade[0].Equals("websocket", StringComparison.OrdinalIgnoreCase))
            {
                Http(stream, 200, Encoding.UTF8.GetBytes("{\"status\":\"ok\",\"code\":0}"), null, "application/json");
                return;
            }

            string accept;
            using (var sha = SHA1.Create()) accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(headers["Sec-WebSocket-Key"][0] + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            string response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n";
            List<string> protocol;
            if (headers.TryGetValue("Sec-WebSocket-Protocol", out protocol)) response += "Sec-WebSocket-Protocol: " + protocol[0].Split(',')[0].Trim() + "\r\n";
            byte[] handshake = Encoding.ASCII.GetBytes(response + "\r\n");
            stream.Write(handshake, 0, handshake.Length);
            stream.ReadTimeout = Timeout.Infinite;
            log.Write("#" + cid + " 客户端已连接");
            bool plainFrames = true;
            LivePush = notice => { try { Send(stream, notice, plainFrames); } catch { } };

            while (!stopped)
            {
                byte[] h = Exact(stream, 2);
                int op = h[0] & 15;
                ulong size = (ulong)(h[1] & 127);
                if (size == 126 || size == 127)
                {
                    byte[] extended = Exact(stream, size == 126 ? 2 : 8);
                    Array.Reverse(extended);
                    size = extended.Length == 2 ? BitConverter.ToUInt16(extended, 0) : BitConverter.ToUInt64(extended, 0);
                }
                J.Need(size <= 128 * 1024 * 1024, "WebSocket 帧过大");
                byte[] mask = (h[1] & 128) != 0 ? Exact(stream, 4) : null;
                byte[] data = Exact(stream, (int)size);
                if (mask != null) for (int i = 0; i < data.Length; i++) data[i] ^= mask[i % 4];

                if (op == 8)
                {
                    string reason = data.Length >= 2 ? "code=" + (data[0] * 256 + data[1]) : "无关闭码";
                    if (data.Length > 2) reason += " text=" + Encoding.UTF8.GetString(data, 2, data.Length - 2);
                    log.Write("#" + cid + " 客户端主动关闭连接（" + reason + "）");
                    Frame(stream, 8, data);
                    return;
                }
                if (op == 9) { Frame(stream, 10, data); continue; }
                if (op != 1) continue;

                // Steam 版是明文 JSON；部分构建走 AES 外壳。按帧首字符判断，两种都收。
                string wireText = Encoding.UTF8.GetString(data).TrimStart('\ufeff', ' ', '\r', '\n', '\t');
                bool plainFrames2 = wireText.StartsWith("{", StringComparison.Ordinal);
                plainFrames = plainFrames2;
                string plain = wireText;
                if (!plainFrames)
                {
                    try { plain = Codec.Decode(wireText); }
                    catch (CryptographicException) { log.Write("密文无法解密，丢弃一帧"); continue; }
                    catch (FormatException) { log.Write("帧不是合法 Base64，丢弃"); continue; }
                }

                int end = plain.LastIndexOf('}');
                Dictionary<string, object> q;
                try { q = J.D(J.Read(end < 0 ? plain : plain.Substring(0, end + 1))); }
                catch (Exception e) { log.Write("JSON 解析失败：" + e.Message); continue; }

                var notifications = J.L();
                string asked = J.S(J.Get(q, "_type", "?"));
                pending = asked;
                Dictionary<string, object> reply = Answer(q, notifications);
                if (asked == "PqLogin")
                {
                    string fresh = J.S(J.Get(reply, "sharedValue", ""));
                    if (fresh.Length > 0) { sharedValue = fresh; sharedResolved = true; }
                }
                // 车速车身包必须发在应答之前：客户端在 Prepare / Start / 频道参数之后
                // 等的是这一帧主动推送，只回应答不推送就会一直停在加载界面。
                if (RaceBody.Needed(asked, q, reply))
                {
                    // 带上车型与当前齿轮档位：车身参数是「叠加在频道基线上的增量」，
                    // 只有按车型给真实值，手感才不是所有车一个样、装齿轮才有反应。
                    string kart = profile.RaceKart();
                    Send(stream, RaceBody.Packet(SharedValue(), kart, profile.RaceGears(kart)), plainFrames);
                    if (++bodyPushes <= 3) log.Write("主动推送车速车身包（触发于 " + asked + "）");
                }
                Send(stream, reply, plainFrames);
                foreach (var notice in notifications) Send(stream, notice, plainFrames);

                string type = J.S(q["_type"]);
                LastRequest = type;
                if (type == "PqLoginComplete" && J.Same(J.Map(reply, "result")["code"], 0))
                {
                    LoginComplete = true;
                    LoginCount++;
                    log.Write("本地登录完成（第 " + LoginCount + " 次）");
                    // 这时客户端已经解壳完毕，先把频道物理参数读出来确认可用，
                    // 免得等到进赛道时才发现读不到、又白等一轮加载。
                    if (channelJson == null && !Diagnostics.ChannelOff) ChannelBody("ChannelParam_KartChannelParam", "");
                }
                string extra = "";
                if (type == "PqSetClientStage") extra = " stage=" + J.S(J.Get(q, "stage", ""));
                else if (type == "PqSignedUrl") extra = " contents=" + J.S(J.Get(q, "contents", "")) + " ids=" + J.A(J.Get(q, "uniqueId", J.L())).Count;
                else if (type == "PqKartGearSet" || type == "PqKartGearReset") extra = " kart=" + J.S(J.Get(q, "kartItemId", ""));
                // 这几类请求的字段名只能从客户端自己发的内容里学，所以一律记下完整请求体。
                bool interesting = type.IndexOf("SkillPoint", StringComparison.Ordinal) >= 0
                    || type.IndexOf("TimeAttack", StringComparison.Ordinal) >= 0
                    || type.IndexOf("CustomGame", StringComparison.Ordinal) >= 0
                    || type.IndexOf("SpeedBodyParam", StringComparison.Ordinal) >= 0;
                if (Diagnostics.LogBody || interesting) extra += " body=" + J.Write(q);
                log.Write("#" + cid + " " + type + " -> " + J.S(reply["_type"]) + " code=" + J.Map(reply, "result")["code"] + extra);
            }
        }

        /// <summary>当前连接的发帧通道；调试口借它往正在跑的游戏里直接推一条通知。</summary>
        public static Action<Dictionary<string, object>> LivePush;

        /// <summary>
        /// 延迟补发：结算应答那一瞬间客户端还停在成绩界面上，会吞掉同批推送，
        /// 等它退回大厅再补一次同样的包，界面才会真的刷新。
        /// </summary>
        public static void PushLater(int delayMs, List<object> packets)
        {
            var channel = LivePush;
            if (channel == null || packets == null || packets.Count == 0) return;
            var copies = new List<Dictionary<string, object>>();
            foreach (object packet in packets)
            {
                var map = packet as Dictionary<string, object>;
                if (map == null) continue;
                copies.Add(J.D(J.Copy(map)));
            }
            if (copies.Count == 0) return;
            System.Threading.Tasks.Task.Run(async () =>
            {
                await System.Threading.Tasks.Task.Delay(delayMs);
                foreach (var packet in copies)
                {
                    try { channel(packet); } catch { }
                }
            });
        }

        /// <summary>
        /// 调试口（只在本地回环）：/debug/push?json=... 直接把一条通知推到客户端，
        /// /debug/room?variant=N 推房间快照的不同变体。改协议时不用重启游戏就能逐项验证。
        /// </summary>
        void ServeDebug(NetworkStream stream, string what, string query)
        {
            var args = new Dictionary<string, string>();
            int mark = query.IndexOf('?');
            if (mark >= 0)
                foreach (string part in query.Substring(mark + 1).Split('&'))
                {
                    int eq = part.IndexOf('=');
                    if (eq > 0) args[part.Substring(0, eq)] = Uri.UnescapeDataString(part.Substring(eq + 1).Replace("+", " "));
                }
            if (LivePush == null) { Http(stream, 200, Encoding.UTF8.GetBytes("{\"error\":\"no client\"}"), null, "application/json"); return; }
            try
            {
                Dictionary<string, object> packet = null;
                string json;
                if (args.ContainsKey("json")) packet = J.D(J.Read(args["json"]));
                else if (what == "room" && args.ContainsKey("variant"))
                    packet = profile.SnapshotVariant((int)J.I(args["variant"]));
                else if (what == "jsonout")
                {
                    json = J.Write(profile.SnapshotVariant(args.ContainsKey("variant") ? (int)J.I(args["variant"]) : 0));
                    Http(stream, 200, Encoding.UTF8.GetBytes(json), null, "application/json");
                    return;
                }
                if (packet == null) { Http(stream, 404); return; }
                LivePush(packet);
                log.Write("调试推送 " + J.Write(packet).Substring(0, Math.Min(160, J.Write(packet).Length)));
                Http(stream, 200, Encoding.UTF8.GetBytes("{\"status\":\"pushed\"}"), null, "application/json");
            }
            catch (Exception error)
            {
                Http(stream, 500, Encoding.UTF8.GetBytes("{\"error\":\"" + error.Message.Replace("\"", "'") + "\"}"), null, "application/json");
            }
        }

        // 计时赛幽灵（.sav）下载：客户端拿到签名 URL 后会按这个名字来取。
        void ServeTrialTower(NetworkStream stream, string method, string name)
        {
            string file = profile.TrialTowerPath(Uri.UnescapeDataString(name));
            if (file == null) { Http(stream, 404); return; }
            try
            {
                byte[] data = File.ReadAllBytes(file);
                Http(stream, 200, method == "HEAD" ? null : data, data.Length);
            }
            catch { Http(stream, 404); }
        }

        void ServeAsset(NetworkStream stream, string method, string key, Dictionary<string, List<string>> headers)
        {
            if (key.Length != 32 || key.Any(c => "0123456789abcdef".IndexOf(c) < 0)) { Http(stream, 404); return; }
            string file = Path.Combine(profile.AssetDirectory, key + ".bin");
            string meta = Path.Combine(profile.AssetDirectory, key + ".json");
            if (method == "GET" || method == "HEAD")
            {
                if (!File.Exists(file)) { Http(stream, 404); return; }
                byte[] data = File.ReadAllBytes(file);
                Http(stream, 200, method == "GET" ? data : null, data.Length);
                return;
            }
            if (method != "PUT") { Http(stream, 405); return; }

            List<string> lengths;
            if (headers.ContainsKey("Transfer-Encoding") || (headers.TryGetValue("Content-Length", out lengths) && lengths.Count > 1)) { Http(stream, 400); return; }
            if (!headers.TryGetValue("Content-Length", out lengths)) { Http(stream, 411); return; }
            long length;
            if (!Int64.TryParse(lengths[0], out length)) { Http(stream, 400); return; }
            if (length <= 0 || length > Profile.MaxAssetBytes) { Http(stream, 413); return; }
            List<string> expect;
            if (headers.TryGetValue("Expect", out expect) && expect.Count == 1 && expect[0].Equals("100-continue", StringComparison.OrdinalIgnoreCase))
            {
                byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                stream.Write(cont, 0, cont.Length);
            }
            byte[] content;
            try { content = Exact(stream, (int)length); }
            catch (EndOfStreamException) { Http(stream, 400); return; }
            File.WriteAllBytes(file, content);
            if (!File.Exists(meta)) File.WriteAllText(meta, "{}", new UTF8Encoding(false));
            Http(stream, 200);
        }

        // 本地表来自别的客户端版本，这几类内容会被本机版本判成非法负载：
        // 只回 `_type + code:0` 的空壳，客户端照常往下走（大厅/赛道都不受影响）。
        static readonly string[] LeanTypes = { "PqQuest", "PqShopAllProductList", "PqOutletInfo", "PqGetPublicDynData", "PqShopKoinProductList" };

        /// <summary>是否只回空壳（排障开关 + 风险类型白名单）。</summary>
        static bool Bare(string t)
        {
            if (Diagnostics.Minimal)
                return t != "PqAuthDev" && t != "PqAuthNxA" && t != "PqLogin"
                    && t != "PqPreAuth" && t != "PqAccountLinkCheck" && t != "PqAuthComplete";
            return Diagnostics.Lean && Array.IndexOf(LeanTypes, t) >= 0;
        }

        public Dictionary<string, object> Answer(Dictionary<string, object> q, List<object> notifications)
        {
            string t = J.S(q["_type"]);
            Dictionary<string, object> result = Template(q);
            if (Bare(t)) return result;
            try
            {
                result = profile.Apply(q, result);
                if (t == "PqServerTime") result["utc"] = J.Now();
                if (t == "PqTimeAttackPrepare" || t == "PqTimeAttackStart")
                    log.Write("计时赛 " + t + " trackId=" + J.S(J.Get(q, "trackId", ""))
                        + " 车身参数=" + (J.S(J.Get(result, "speedBodyParamStr", "")).Length > 0 ? "有" : "无"));
                if (t == "PqAwsLatencyInfo")
                {
                    var measured = J.L();
                    foreach (var v in J.A(q["awsLatencyInfoList"]).Select(J.D))
                        measured.Add(J.M("region", J.S(v["region"]), "pingMs", J.I(v["pingMs"])));
                    notifications.Add(J.M("_type", "PcAwsLatencyInfo", "awsLatencyInfoList", measured));
                }
                object local = J.Get(result, "_localNotifications");
                object push = J.Get(result, "_localPerformancePush");
                result.Remove("_localNotifications");
                result.Remove("_localPerformancePush");
                if (local != null) notifications.AddRange(J.A(local));
                if (push != null) notifications.Add(push);
                return result;
            }
            catch (Exception error)
            {
                if (!(error is ArgumentException || error is KeyNotFoundException || error is InvalidOperationException || error is OverflowException))
                    throw;
                notifications.Clear();
                bool typed = error is PerformanceUnavailable || new[]
                {
                    "PqKartUpgrade","PqKartGearSet","PqKartGearReset","PqCheckString","PqLicenseStart","PqTimeAttackUpdate",
                    "PqRiderNameChangeInfo","PqRiderNameChangeReserve","PqRiderNameChangeConfirm","PqRiderNameChangeReserveCancel",
                    "PqRiderNameDuplicateCheck","PqSetRiderName"
                }.Contains(t);
                log.Write("本地拒绝 " + t + "：" + error.Message);
                if (error.StackTrace != null)
                    foreach (var frame in error.StackTrace.Split('\n').Take(4))
                        log.Write("  栈 " + frame.Trim());
                return J.M("_type", typed ? "Pr" + t.Substring(2) : "PrPacket", "reqId", J.Get(q, "reqId"),
                    "result", J.M("code", 10001), "desc", error is PerformanceUnavailable ? error.Message : "本地操作不可用或参数非法");
            }
        }

        /// <summary>按客户端的叫法找回本地表：有的带 .json 后缀、有的不带，名字也不完全一致。</summary>
        bool DynTemplate(string type, string asked, out object cached)
        {
            cached = null;
            string bare = asked.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? asked.Substring(0, asked.Length - 5) : asked;
            string[] candidates = new[]
            {
                asked,
                bare,
                bare + ".json",
                bare.StartsWith("TextLocalization", StringComparison.Ordinal) ? "TextLocalization.json" : null
            };
            foreach (string name in candidates)
            {
                if (name == null) continue;
                if (templates.TryGetValue(type + "|" + name, out cached)) return true;
            }
            return false;
        }

        Dictionary<string, object> Template(Dictionary<string, object> q)
        {
            string t = J.S(q["_type"]);
            var r = J.M("_type", "PrPacket", "reqId", J.Get(q, "reqId"), "result", J.M("code", 0), "desc", "");
            // 二分开关：只回空壳（见 Bare）。
            if (Bare(t))
            {
                r["_type"] = ReplyTypes.For(t, "PrPacket");
                return r;
            }
            if (t == "PqGetPublicDynData")
            {
                // 客户端把这条应答当固定结构解析，字段缺一个就判定坏帧并关闭连接。
                // 没有对应内容时按“无数据”回完整空壳，而不是只回一个 code。
                string asked = J.S(J.Get(q, "name", ""));
                string askedHash = J.S(J.Get(q, "hash", ""));
                object cached;
                Dictionary<string, object> body = null;
                if (Diagnostics.DynAllowed(asked) && DynTemplate(t, asked, out cached)) body = J.D(J.Read(J.S(cached)));
                // 频道物理参数：本地没有现成表，但客户端自己的构造函数里带着厂商默认值，
                // 进任何赛道之前都必须把这张表给出去，否则就停在加载界面。
                if (body == null && !Diagnostics.ChannelOff && asked.IndexOf("ChannelParam", StringComparison.Ordinal) >= 0)
                    body = ChannelBody(asked, askedHash);
                if (body == null)
                {
                    lock (DynSeen)
                        if (DynSeen.Add(asked)) log.Write("客户端询问动态数据 " + asked + "（按空壳应答）");
                    return J.M("_type", "PrGetPublicDynData", "reqId", J.Get(q, "reqId"), "result", J.M("code", 0), "desc", "",
                        "name", asked, "hash", askedHash, "hasData", false, "isBinary", false, "data", "",
                        "isCompressed", false, "uncompressedSize", 0, "compressedData", "");
                }
                log.Write("下发动态数据 " + asked + "（" + J.S(body["data"]).Length + " 字节）");
                body["reqId"] = J.Get(q, "reqId");
                body["name"] = asked;
                body["hash"] = askedHash;
                J.EnsureMap(body, "result")["code"] = 0;
                return body;
            }
            switch (t)
            {
                case "PqConvertKoin":
                    r["_type"] = "PrConvertKoin"; r["changes"] = J.L(); return r;
                case "PqGetStickerStockDownloadList":
                    J.Put(r, J.M("_type", "PrGetStickerStockDownloadList", "rev", 1, "maxStickerCount", 1000, "list", J.L())); return r;
                case "PqOutletProduct":
                    J.Put(r, J.M("_type", "PrOutletProduct", "products", J.L(),
                        "outletData", J.M("products_S", J.L(), "products_AB", J.L(), "updateDate", J.Now()), "soldout", true)); return r;
                case "PqShopBalanceNxA":
                    J.Put(r, J.M("_type", "PrShopBalanceNxA", "currency", "", "totalBalance", "0")); return r;
                case "PqSignedUrl":
                    {
                        // contents=trialtower：客户端要计时赛幽灵记录的下载地址。
                        // 有本机 .sav 就给本地 URL（/trialtower/&lt;文件名&gt;），没有就留空表，让客户端跳过。
                        r["_type"] = "PrSignedUrl";
                        var urls = J.M();
                        if (J.S(J.Get(q, "contents", "")) == "trialtower")
                            foreach (var id in J.A(J.Get(q, "uniqueId", J.L())))
                            {
                                string ghost = J.S(id);
                                if (profile.TrialTowerPath(ghost) != null)
                                    urls[ghost] = "http://127.0.0.1:" + Port + "/trialtower/" + ghost;
                            }
                        r["signedUrl"] = urls;
                        return r;
                    }
            }

            object text;
            string name = J.Get(q, "name") as string;
            if ((name != null && templates.TryGetValue(t + "|" + name, out text)) || templates.TryGetValue(t, out text))
            {
                r = J.D(J.Read(J.S(text)));
                r["reqId"] = J.Get(q, "reqId");
            }
            else
            {
                r["_type"] = ReplyTypes.For(t, "PrPacket");
                if (!ReplyTypes.Has(t)) log.Write("未登记请求类型 " + t + "（按 PrPacket 空壳应答，若客户端异常请优先补这张表）");
            }

            if (J.S(r["_type"]) == "PrTimeAttackStart")
            {
                string track = J.S(J.Get(q, "trackId", J.Get(r, "trackId", "")));
                r["trackId"] = track;
                r["startTime"] = J.Now();
                r["gameId"] = track + "_" + J.Millis();
            }
            if (t == "PqLogin")
            {
                string now = J.Now();
                r["loginTime"] = now;
                r["utcNow"] = now;
                r["accPlayTimeSec"] = 0;
                var alliance = J.Get(r, "allianceBattle") as Dictionary<string, object>;
                if (alliance != null) alliance["group"] = "";
                string region = J.S(J.Get(r, "serverRegionId", ""));
                J.Need(region.Length > 0 && !region.Any(c => "=[];".Contains(c)), "服务器区域标识非法");
                J.EnsureMap(r, "serverSetting")["pingServers"] = region + "=[127.0.0.1:" + PingPort + "];";
                log.Write("下发 pingServers=" + J.S(J.Get(J.EnsureMap(r, "serverSetting"), "pingServers", "?")) + "（UDP 实际监听 " + PingPort + "）");
            }
            // 认证链：客户端拿到 PrAuth 里的 addr 才继续往下走。
            // Steam 版走 PqAuthDev，AES 版走 PqAuthNxA，两者都要回“带地址的 PrAuth”。
            if (t == "PqAuthDev" || t == "PqAuthNxA")
            {
                r = J.M("_type", "PrAuth", "reqId", J.Get(q, "reqId"), "result", J.M("code", 0), "desc", "",
                    "addr", "ws://127.0.0.1:" + Port, "token", Account, "bNew", false,
                    "protocolHash", "", "userIp", "127.0.0.1", "bChangeName", false,
                    "optionSetting", profile.OptionSetting);
            }
            // 没有车手名时让客户端走它自己的“起名 + 查重”流程：
            // bChangeName=true 是客户端认的开关，它会在进大厅前弹输入框，
            // 边输边发 PqCheckString 查重，确认后发 PqSetRiderName 落档。
            // 起名开关放在“认证之后、登录应答之前”这一段：
            // 认证阶段就置 true 时，客户端会在主连接还没登录的情况下弹对话框，
            // 点确认时它既发不出请求、也拿不到查重结果，只会提示“连接失败/更改失败”。
            // 改到 PrLogin 里带下去，客户端是在完整登录之后才起名，请求能正常到网关。
            if (t == "PqAuthComplete" || t == "PqAuthDev" || t == "PqAuthNxA")
            {
                r["bChangeName"] = profile.NeedRiderName;
                r["bNew"] = profile.NeedRiderName;
                log.Write("认证应答 " + t + "：bChangeName=" + profile.NeedRiderName + "（当前车手名「" + profile.RiderName + "」）");
            }
            if (t == "PqLogin" && profile.NeedRiderName)
            {
                r["bChangeName"] = true;
                log.Write("登录应答：还没有车手名，已下发 bChangeName=true");
            }
            if (t == "PqOutletInfo") r["outletProbUrl"] = "";
            return r;
        }

        /// <summary>
        /// 取登录应答里的 sharedValue（客户端据此派生车速包密钥）。
        /// 登录帧还没到时先读模板里的值，二者一致；模板缺失就返回空，退化成“清除账号车身”。
        /// </summary>
        string SharedValue()
        {
            if (sharedResolved) return sharedValue;
            object login;
            if (templates.TryGetValue("PqLogin", out login))
            {
                try { sharedValue = J.S(J.Get(J.D(J.Read(J.S(login))), "sharedValue", "")); }
                catch { sharedValue = ""; }
            }
            sharedResolved = true;
            return sharedValue;
        }

        /// <summary>
        /// 组装频道物理参数应答。数据来自客户端自身（读它自己的构造函数），
        /// 读不到就返回 null，让上层按空壳应答并留下日志。
        /// </summary>
        Dictionary<string, object> ChannelBody(string asked, string hash)
        {
            if (channelJson == null)
            {
                channelJson = ChannelParam.Read(GameProcess, channelTried ? (Action<string>)null : log.Write);
                if (channelJson != null)
                    log.Write("频道参数已就绪（取自客户端本体）：" + ChannelParam.Describe(channelJson));
                else if (!channelTried)
                    log.Write("频道参数暂不可读：此时进赛道会停在加载界面");
                channelTried = true;
            }
            if (channelJson == null) return null;
            return J.M("_type", "PrGetPublicDynData", "reqId", 0, "result", J.M("code", 0), "desc", "",
                "name", asked, "hash", hash, "hasData", true, "isBinary", false, "data", channelJson,
                "isCompressed", false, "uncompressedSize", 0, "compressedData", "");
        }

        public void Dispose()
        {
            stopped = true;
            try { listener.Stop(); } catch { }
            try { ping.Close(); } catch { }
            lock (clients) foreach (var client in clients.ToList()) { try { client.Close(); } catch { } }
            log.Write("服务端已关闭");
        }
    }
}
