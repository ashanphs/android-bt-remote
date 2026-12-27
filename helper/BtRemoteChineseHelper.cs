using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BtRemoteChineseHelper
{
    /// <summary>
    /// Optional Windows companion for Bluetooth Remote's Chinese direct-input mode.
    /// It receives UTF-8 text over the local network and inserts it into the active
    /// window with SendInput(KEYEVENTF_UNICODE), which works for Chinese and emoji.
    /// </summary>
    internal static class Program
    {
        private const int DefaultTcpPort = 39876;
        private const int DiscoveryPort = 39877;
        private const string DiscoveryRequest = "BTREMOTE_DISCOVER_V1";
        private const string DiscoveryPrefix = "BTREMOTE_HELPER_V1 ";
        private const int MaxLineLength = 2 * 1024 * 1024;

        private static readonly object InjectionLock = new object();
        private static readonly string Token = CreateToken();
        private static int _tcpPort = DefaultTcpPort;
        private static volatile bool _running = true;
        private static bool _dryRun;

        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            _dryRun = Array.IndexOf(args, "--dry-run") >= 0;
            Console.Title = "Bluetooth Remote - Chinese Input Helper";

            TcpListener tcp = StartTcpListener();
            if (tcp == null)
            {
                Console.Error.WriteLine("ERROR: Could not listen on ports 39876-39885.");
                Console.Error.WriteLine("Close another helper instance or a program using those ports, then try again.");
                return 2;
            }

            UdpClient udp;
            try
            {
                udp = new UdpClient(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            }
            catch (SocketException ex)
            {
                Console.Error.WriteLine("ERROR: Could not listen for phone discovery on UDP port " + DiscoveryPort + ": " + ex.Message);
                try { tcp.Stop(); } catch { }
                return 3;
            }

            Thread udpThread = new Thread(delegate() { DiscoveryLoop(udp); });
            udpThread.IsBackground = true;
            udpThread.Start();

            Console.WriteLine();
            Console.WriteLine("Bluetooth Remote - Chinese Input Helper");
            Console.WriteLine("========================================");
            Console.WriteLine("Keep this window open while you use Chinese direct input.");
            Console.WriteLine("On the phone: open the remote keyboard and tap the 中 button.");
            Console.WriteLine("Type Chinese in the phone's normal input field, then tap Send.");
            Console.WriteLine();
            Console.WriteLine("TCP port: " + _tcpPort.ToString(CultureInfo.InvariantCulture));
            Console.WriteLine("Discovery port: " + DiscoveryPort.ToString(CultureInfo.InvariantCulture));
            Console.WriteLine("Pairing token (this run): " + Token);
            Console.WriteLine("Local IPv4 addresses: " + string.Join(", ", GetLocalIPv4Addresses().ToArray()));
            Console.WriteLine();
            Console.WriteLine("If Windows Firewall asks, allow this program on Private networks.");
            Console.WriteLine("The helper inserts text into whichever window is active on the PC.");
            if (_dryRun) Console.WriteLine("DRY-RUN MODE: received text is printed, not injected.");
            Console.WriteLine("Press Ctrl+C to quit.");
            Console.WriteLine();

            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                _running = false;
                try { tcp.Stop(); } catch { }
                try { udp.Close(); } catch { }
            };

            while (_running)
            {
                try
                {
                    TcpClient client = tcp.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(delegate(object state) { HandleClient((TcpClient)state); }, client);
                }
                catch (SocketException)
                {
                    if (_running) Thread.Sleep(100);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }
            return 0;
        }

        private static TcpListener StartTcpListener()
        {
            for (int offset = 0; offset < 10; offset++)
            {
                int port = DefaultTcpPort + offset;
                TcpListener listener = null;
                try
                {
                    listener = new TcpListener(IPAddress.Any, port);
                    listener.Start();
                    _tcpPort = port;
                    return listener;
                }
                catch (SocketException)
                {
                    if (listener != null)
                    {
                        try { listener.Stop(); } catch { }
                    }
                }
            }
            return null;
        }

        private static string CreateToken()
        {
            byte[] bytes = new byte[8];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            StringBuilder builder = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++) builder.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            return builder.ToString();
        }

        private static List<string> GetLocalIPv4Addresses()
        {
            List<string> addresses = new List<string>();
            try
            {
                NetworkInterface[] interfaces = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < interfaces.Length; i++)
                {
                    NetworkInterface ni = interfaces[i];
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    UnicastIPAddressInformationCollection unicast = ni.GetIPProperties().UnicastAddresses;
                    for (int j = 0; j < unicast.Count; j++)
                    {
                        UnicastIPAddressInformation ua = unicast[j];
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        {
                            string value = ua.Address.ToString();
                            if (!addresses.Contains(value)) addresses.Add(value);
                        }
                    }
                }
            }
            catch
            {
                // Address listing is informational only.
            }
            return addresses;
        }

        private static void DiscoveryLoop(UdpClient udp)
        {
            while (_running)
            {
                try
                {
                    IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] request = udp.Receive(ref remote);
                    string message = Encoding.UTF8.GetString(request).Trim();
                    if (message != DiscoveryRequest) continue;

                    string machineName = Convert.ToBase64String(Encoding.UTF8.GetBytes(Environment.MachineName));
                    string reply = DiscoveryPrefix
                        + _tcpPort.ToString(CultureInfo.InvariantCulture)
                        + " " + Token
                        + " " + machineName;
                    byte[] bytes = Encoding.UTF8.GetBytes(reply);
                    udp.Send(bytes, bytes.Length, remote);
                }
                catch (SocketException)
                {
                    if (!_running) break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Discovery error: " + ex.Message);
                }
            }
        }

        private static void HandleClient(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.ReceiveTimeout = 5000;
                    client.SendTimeout = 5000;
                    using (NetworkStream stream = client.GetStream())
                    using (StreamReader reader = new StreamReader(stream, new UTF8Encoding(false), false, 4096, true))
                    using (StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, true))
                    {
                        writer.NewLine = "\n";
                        string line = reader.ReadLine();
                        if (line == null)
                        {
                            WriteResponse(writer, "ERR empty");
                            return;
                        }
                        if (line.Length > MaxLineLength)
                        {
                            WriteResponse(writer, "ERR too_large");
                            return;
                        }

                        string[] parts = line.Split(new char[] { ' ' }, 3);
                        if (parts.Length != 3 || parts[0] != "BTREMOTE1")
                        {
                            WriteResponse(writer, "ERR bad_request");
                            return;
                        }
                        if (!FixedTimeEquals(parts[1], Token))
                        {
                            WriteResponse(writer, "ERR unauthorized");
                            return;
                        }

                        string text;
                        try
                        {
                            text = Encoding.UTF8.GetString(Convert.FromBase64String(parts[2]));
                        }
                        catch (FormatException)
                        {
                            WriteResponse(writer, "ERR bad_base64");
                            return;
                        }

                        if (TypeText(text))
                        {
                            WriteResponse(writer, "OK");
                            Console.WriteLine(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                                + "  Typed " + text.Length.ToString(CultureInfo.InvariantCulture)
                                + " characters from " + client.Client.RemoteEndPoint);
                        }
                        else
                        {
                            WriteResponse(writer, "ERR injection_failed");
                            Console.Error.WriteLine("Windows rejected the Unicode input. Make sure the target window is not elevated and the desktop is unlocked.");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Connection error: " + ex.Message);
            }
        }

        private static void WriteResponse(StreamWriter writer, string response)
        {
            try
            {
                writer.WriteLine(response);
                writer.Flush();
            }
            catch
            {
                // The phone may have disconnected already.
            }
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null) return false;
            int diff = a.Length ^ b.Length;
            int length = Math.Min(a.Length, b.Length);
            for (int i = 0; i < length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static bool TypeText(string text)
        {
            if (_dryRun)
            {
                Console.WriteLine("[dry-run] " + text.Replace("\r", "\\r").Replace("\n", "\\n"));
                return true;
            }

            lock (InjectionLock)
            {
                List<INPUT> inputs = new List<INPUT>();
                for (int i = 0; i < text.Length; i++)
                {
                    char ch = text[i];
                    if (ch == '\r') continue;
                    if (ch == '\n') AddVirtualKey(inputs, 0x0D);
                    else if (ch == '\t') AddVirtualKey(inputs, 0x09);
                    else if (ch == '\b') AddVirtualKey(inputs, 0x08);
                    else AddUnicode(inputs, ch);
                }
                if (inputs.Count == 0) return true;

                INPUT[] array = inputs.ToArray();
                uint sent = SendInput((uint)array.Length, array, Marshal.SizeOf(typeof(INPUT)));
                return sent == array.Length;
            }
        }

        private static void AddUnicode(List<INPUT> inputs, char ch)
        {
            INPUT down = new INPUT();
            down.type = 1; // INPUT_KEYBOARD
            down.u.ki.wScan = ch;
            down.u.ki.dwFlags = 0x0004; // KEYEVENTF_UNICODE
            inputs.Add(down);

            INPUT up = new INPUT();
            up.type = 1;
            up.u.ki.wScan = ch;
            up.u.ki.dwFlags = 0x0004 | 0x0002; // KEYEVENTF_UNICODE | KEYEVENTF_KEYUP
            inputs.Add(up);
        }

        private static void AddVirtualKey(List<INPUT> inputs, ushort virtualKey)
        {
            INPUT down = new INPUT();
            down.type = 1;
            down.u.ki.wVk = virtualKey;
            inputs.Add(down);

            INPUT up = new INPUT();
            up.type = 1;
            up.u.ki.wVk = virtualKey;
            up.u.ki.dwFlags = 0x0002; // KEYEVENTF_KEYUP
            inputs.Add(up);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION u;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    }
}
