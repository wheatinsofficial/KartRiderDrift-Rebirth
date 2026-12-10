using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Rebirth
{
    /// <summary>
    /// 频道物理参数（ChannelParam_KartChannelParam）。
    ///
    /// 客户端进入任何赛道前都会先向服务端要这张表，拿不到就一直停在加载界面。
    /// 表里是 18 个浮点：质量、空气阻力、加速度、漂移相关系数等。
    ///
    /// 这些值我们没有自己编：游戏本体 FKtKartChannelParam 的构造函数把 18 个常量
    /// 以立即数形式直接写进自己的代码段（C7 01 imm32 / C7 41 xx imm32 这种编码），
    /// 所以只要在进程里把那段构造函数读出来，就能还原出厂商设定的默认值。
    /// exe 带壳，磁盘上是加密的，必须等客户端自己解壳后才能读到。
    /// </summary>
    static class ChannelParam
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, IntPtr size, out IntPtr read);

        // 构造函数在映像中的相对地址与长度（这个版本固定）。
        const long ConstructorRva = 0x1bd2870;
        const int ConstructorLength = 129;

        // 字段顺序必须与构造函数里的写入顺序一致；名字取自客户端自己的反射名表
        // （KartChannelParam 结构的属性名，运行时能在客户端内存里找到同一批字符串）。
        static readonly string[] Fields = new string[]
        {
            "mass", "airFriction", "dragFactor", "forwardAccelForce", "backwardAccelForce",
            "gripBrake", "slipBrake", "maxSteerDeg", "steerConstraint", "frontGripFactor",
            "rearGripFactor", "driftTrigFactor", "driftTrigTime", "driftSlipFactor",
            "driftEscapeForce", "cornerDrawFactor", "driftMaxGauge", "transAccelFactor"
        };

        /// <summary>
        /// 读出 18 个默认值并拼成客户端要的 JSON。失败返回 null，由调用方决定怎么兜底。
        /// process 为空时自己按进程名找客户端，这样无论是启动器拉起还是外部手动启动都能读到。
        /// </summary>
        public static string Read(Process process, Action<string> note)
        {
            if (process == null || Exited(process))
                process = FindGame();
            if (process == null) return null;
            try
            {
                if (process.HasExited) return null;
                ProcessModule module = process.MainModule;
                if (module == null) return null;
                long image = module.BaseAddress.ToInt64();
                var code = new byte[ConstructorLength];
                IntPtr read;
                if (!ReadProcessMemory(process.Handle, new IntPtr(image + ConstructorRva), code, new IntPtr(code.Length), out read)
                    || read.ToInt64() != code.Length)
                {
                    if (note != null) note("频道参数：客户端代码段还没解壳，读不到构造函数");
                    return null;
                }
                float[] values = Decode(code);
                if (values == null)
                {
                    if (note != null) note("频道参数：构造函数字节特征不匹配（可能不是这个客户端版本）");
                    return null;
                }
                return Encode(values);
            }
            catch (Exception e)
            {
                if (note != null) note("频道参数读取失败：" + e.GetType().Name + " " + e.Message);
                return null;
            }
        }

        static bool Exited(Process process)
        {
            try { return process.HasExited; }
            catch { return true; }
        }

        /// <summary>按进程名找正在跑的客户端（同一时刻只允许一个实例）。</summary>
        public static Process FindGame()
        {
            try
            {
                Process[] found = Process.GetProcessesByName("KartDrift-Win64-Shipping");
                foreach (Process p in found)
                {
                    if (Exited(p)) { try { p.Dispose(); } catch { } continue; }
                    return p;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 按指令编码还原常量：C7 01 &lt;f0&gt; / 48 8B C1 / C7 41 04 &lt;f1&gt; ... / C7 41 44 &lt;f17&gt; / C3
        /// </summary>
        static float[] Decode(byte[] code)
        {
            if (code.Length != ConstructorLength) return null;
            if (code[0] != 0xc7 || code[1] != 0x01) return null;
            if (code[6] != 0x48 || code[7] != 0x8b || code[8] != 0xc1) return null;
            if (code[ConstructorLength - 1] != 0xc3) return null;
            for (int i = 1; i < Fields.Length; i++)
            {
                int at = 9 + (i - 1) * 7;
                if (code[at] != 0xc7 || code[at + 1] != 0x41 || code[at + 2] != i * 4) return null;
            }
            var values = new float[Fields.Length];
            values[0] = BitConverter.ToSingle(code, 2);
            for (int i = 1; i < Fields.Length; i++) values[i] = BitConverter.ToSingle(code, 12 + (i - 1) * 7);
            foreach (float v in values)
                if (Single.IsNaN(v) || Single.IsInfinity(v)) return null;
            return values;
        }

        static string Encode(float[] values)
        {
            var text = new StringBuilder("{");
            for (int i = 0; i < Fields.Length; i++)
            {
                if (i > 0) text.Append(',');
                text.Append('"').Append(Fields[i]).Append("\":");
                text.Append(values[i].ToString("R", CultureInfo.InvariantCulture));
            }
            return text.Append('}').ToString();
        }

        /// <summary>诊断用：把读到的值写成一行 "质量=100 空气阻力=3 ..."，便于对着日志核对。</summary>
        public static string Describe(string json)
        {
            if (String.IsNullOrEmpty(json)) return "-";
            return json.Trim('{', '}').Replace("\":", "=").Replace("\"", " ");
        }
    }
}
