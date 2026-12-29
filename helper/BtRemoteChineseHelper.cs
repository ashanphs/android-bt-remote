using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace BtRemoteChineseHelper
{
    /// <summary>
    /// Windows tray panel for Bluetooth Remote's Chinese direct-input mode.
    /// Receives UTF-8 text over the local network and inserts it into the active
    /// window with SendInput(KEYEVENTF_UNICODE), which works for Chinese and emoji.
    /// </summary>
    internal static class Program
    {
        private const int DefaultTcpPort = 39876;
        private const int DiscoveryPort = 39877;
        private const string DiscoveryRequest = "BTREMOTE_DISCOVER_V1";
        private const string DiscoveryPrefix = "BTREMOTE_HELPER_V1 ";
        private const int MaxLineLength = 2 * 1024 * 1024;
        private const string InstanceMutexName = @"Local\BtRemoteChineseHelper.SingleInstance.v1";
        private const string ShowPanelEventName = @"Local\BtRemoteChineseHelper.ShowPanel.v1";

        private static readonly object InjectionLock = new object();
        private static readonly string Token = CreateToken();
        private static readonly Bitmap IconBitmap = CreateIconBitmap();
        private static readonly Icon TrayIconImage = Icon.FromHandle(IconBitmap.GetHicon());

        private static int _tcpPort = DefaultTcpPort;
        private static volatile bool _running = true;
        private static volatile bool _exiting;
        private static bool _dryRun;
        private static TcpListener _tcpListener;
        private static UdpClient _udpClient;
        private static HelperForm _panel;
        private static NotifyIcon _tray;
        private static EventWaitHandle _showPanelEvent;
        private static Mutex _instanceMutex;

        [STAThread]
        private static int Main(string[] args)
        {
            _dryRun = Array.IndexOf(args, "--dry-run") >= 0;
            bool startHidden = Array.IndexOf(args, "--show") < 0;

            bool createdNew;
            _instanceMutex = new Mutex(true, InstanceMutexName, out createdNew);
            if (!createdNew)
            {
                // A second launch should not raise a port-conflict dialog. Ask the
                // existing tray instance to show its panel and exit quietly.
                _instanceMutex.Dispose();
                try
                {
                    using (EventWaitHandle existing = EventWaitHandle.OpenExisting(ShowPanelEventName))
                    {
                        existing.Set();
                    }
                }
                catch
                {
                    // The first instance is still starting or is already exiting.
                }
                return 0;
            }
            _showPanelEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowPanelEventName);

            _tcpListener = StartTcpListener();
            if (_tcpListener == null)
            {
                MessageBox.Show(
                    "无法监听端口 39876-39885。请关闭其他中文直输助手或占用这些端口的程序。",
                    "中文直输助手", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 2;
            }

            try
            {
                _udpClient = new UdpClient(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            }
            catch (SocketException ex)
            {
                MessageBox.Show(
                    "无法监听 UDP " + DiscoveryPort.ToString(CultureInfo.InvariantCulture) + "：" + ex.Message,
                    "中文直输助手", MessageBoxButtons.OK, MessageBoxIcon.Error);
                try { _tcpListener.Stop(); } catch { }
                return 3;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            _panel = new HelperForm(
                Token,
                _tcpPort,
                DiscoveryPort,
                GetLocalIPv4Addresses(),
                _dryRun);

            _tray = new NotifyIcon();
            _tray.Icon = TrayIconImage;
            _tray.Text = "中文直输助手 · 双击打开";
            _tray.Visible = true;
            _tray.DoubleClick += delegate(object sender, EventArgs e) { ShowPanel(); };

            MenuItem openItem = new MenuItem("打开面板", delegate(object sender, EventArgs e) { ShowPanel(); });
            MenuItem copyItem = new MenuItem("复制本次配对码", delegate(object sender, EventArgs e)
            {
                try { Clipboard.SetText(Token); } catch { }
            });
            MenuItem exitItem = new MenuItem("退出", delegate(object sender, EventArgs e) { ExitApplication(); });
            _tray.ContextMenu = new ContextMenu(new MenuItem[] { openItem, copyItem, exitItem });

            // Ensure the form has a message-loop handle before another launch can
            // ask it to surface. Accessing Handle does not make the window visible.
            IntPtr panelHandle = _panel.Handle;

            Thread showThread = new Thread(delegate()
            {
                while (_running)
                {
                    try
                    {
                        if (_showPanelEvent.WaitOne(500))
                        {
                            try { _panel.BeginInvoke(new Action(ShowPanel)); } catch { }
                        }
                    }
                    catch
                    {
                        break;
                    }
                }
            });
            showThread.IsBackground = true;
            showThread.Start();

            Thread udpThread = new Thread(delegate() { DiscoveryLoop(_udpClient); });
            udpThread.IsBackground = true;
            udpThread.Start();

            Thread tcpThread = new Thread(delegate() { AcceptLoop(_tcpListener); });
            tcpThread.IsBackground = true;
            tcpThread.Start();

            if (!startHidden)
            {
                ShowPanel();
            }
            else
            {
                _panel.ShowInTaskbar = false;
                _tray.ShowBalloonTip(2500, "中文直输助手", "已在任务栏托盘运行，双击“中”图标可打开面板。", ToolTipIcon.Info);
            }

            Application.Run();
            try
            {
                if (_showPanelEvent != null)
                {
                    _showPanelEvent.Set();
                    _showPanelEvent.Close();
                }
            }
            catch { }
            try { _instanceMutex.ReleaseMutex(); } catch { }
            try { _instanceMutex.Dispose(); } catch { }
            return 0;
        }

        private static void ShowPanel()
        {
            if (_exiting) return;
            try
            {
                _panel.ShowInTaskbar = true;
                _panel.Show();
                _panel.WindowState = FormWindowState.Normal;
                _panel.BringToFront();
                _panel.Activate();
            }
            catch
            {
                // The UI thread may already be shutting down.
            }
        }

        private static void ExitApplication()
        {
            _exiting = true;
            _running = false;
            try
            {
                if (_tray != null)
                {
                    _tray.Visible = false;
                    _tray.Dispose();
                }
            }
            catch { }
            try { if (_tcpListener != null) _tcpListener.Stop(); } catch { }
            try { if (_udpClient != null) _udpClient.Close(); } catch { }
            try { if (_panel != null && !_panel.IsDisposed) _panel.Close(); } catch { }
            Application.Exit();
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

        private static Bitmap CreateIconBitmap()
        {
            Bitmap bitmap = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                g.FillEllipse(Brushes.RoyalBlue, 1, 1, 30, 30);
                Font font = new Font("Microsoft YaHei", 15, FontStyle.Bold, GraphicsUnit.Pixel);
                try
                {
                    StringFormat format = new StringFormat();
                    format.Alignment = StringAlignment.Center;
                    format.LineAlignment = StringAlignment.Center;
                    g.DrawString("中", font, Brushes.White, new RectangleF(0, 0, 32, 32), format);
                }
                catch
                {
                    // Fall back to a simple white glyph if the CJK font is unavailable.
                    g.FillRectangle(Brushes.White, 10, 10, 12, 12);
                }
                finally
                {
                    font.Dispose();
                }
            }
            return bitmap;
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

        private static void AddLog(string message)
        {
            if (_panel != null)
            {
                try { _panel.AppendLog(message); } catch { }
            }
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
                    AddLog("手机发现请求：" + remote.Address);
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
                    AddLog("发现错误：" + ex.Message);
                }
            }
        }

        private static void AcceptLoop(TcpListener listener)
        {
            while (_running)
            {
                try
                {
                    TcpClient client = listener.AcceptTcpClient();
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
                            AddLog("已拒绝未授权连接：" + client.Client.RemoteEndPoint);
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
                            AddLog("已输入 " + text.Length.ToString(CultureInfo.InvariantCulture)
                                + " 个字符，来自 " + client.Client.RemoteEndPoint);
                            if (_dryRun)
                            {
                                AddLog("[dry-run] " + text.Replace("\r", "\\r").Replace("\n", "\\n"));
                            }
                        }
                        else
                        {
                            WriteResponse(writer, "ERR injection_failed");
                            AddLog("Windows 拒绝了 Unicode 输入。请解锁桌面，并以与目标窗口相同的权限运行助手。");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AddLog("连接错误：" + ex.Message);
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
            if (_dryRun) return true;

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

        private sealed class HelperForm : Form
        {
            private delegate void LogDelegate(string text);
            private readonly TextBox _log;

            public HelperForm(string token, int tcpPort, int discoveryPort, List<string> addresses, bool dryRun)
            {
                Text = "中文直输助手";
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = false;
                MinimizeBox = false;
                StartPosition = FormStartPosition.CenterScreen;
                ClientSize = new Size(430, 300);
                BackColor = SystemColors.Window;
                Font = new Font("Microsoft YaHei UI", 9, FontStyle.Regular, GraphicsUnit.Point);

                Label title = new Label();
                title.Text = "蓝牙遥控器 · 中文直输助手";
                title.Font = new Font("Microsoft YaHei UI", 12, FontStyle.Bold, GraphicsUnit.Point);
                title.ForeColor = Color.RoyalBlue;
                title.Location = new Point(16, 12);
                title.AutoSize = true;
                Controls.Add(title);

                Label subtitle = new Label();
                subtitle.Text = "保持此程序运行，点任务栏托盘图标可隐藏/恢复。";
                subtitle.ForeColor = Color.DimGray;
                subtitle.Location = new Point(16, 38);
                subtitle.AutoSize = true;
                Controls.Add(subtitle);

                TextBox info = new TextBox();
                info.ReadOnly = true;
                info.Multiline = true;
                info.BorderStyle = BorderStyle.None;
                info.BackColor = BackColor;
                info.Location = new Point(16, 62);
                info.Size = new Size(398, 82);
                info.Text = "配对码（本次运行）：" + token + Environment.NewLine
                    + "TCP 端口：" + tcpPort.ToString(CultureInfo.InvariantCulture)
                    + "   发现端口：" + discoveryPort.ToString(CultureInfo.InvariantCulture) + Environment.NewLine
                    + "本机 IPv4：" + string.Join(", ", addresses.ToArray()) + Environment.NewLine
                    + (dryRun ? "模式：测试（只记录，不输入）" : "模式：正常（插入当前窗口）");
                Controls.Add(info);

                Label logLabel = new Label();
                logLabel.Text = "状态";
                logLabel.Location = new Point(16, 150);
                logLabel.AutoSize = true;
                Controls.Add(logLabel);

                _log = new TextBox();
                _log.ReadOnly = true;
                _log.Multiline = true;
                _log.ScrollBars = ScrollBars.Vertical;
                _log.BackColor = SystemColors.ControlLightLight;
                _log.Location = new Point(16, 170);
                _log.Size = new Size(398, 82);
                _log.Text = "已启动。手机键盘面板会自动连接，打开后直接输入中文即可。" + Environment.NewLine
                    + "Windows 防火墙询问时，请仅允许“专用网络”。" + Environment.NewLine;
                Controls.Add(_log);

                Button hideButton = new Button();
                hideButton.Text = "隐藏到托盘";
                hideButton.Location = new Point(238, 262);
                hideButton.Size = new Size(90, 28);
                hideButton.Click += delegate(object sender, EventArgs e) { HideToTray(); };
                Controls.Add(hideButton);

                Button exitButton = new Button();
                exitButton.Text = "退出";
                exitButton.Location = new Point(334, 262);
                exitButton.Size = new Size(80, 28);
                exitButton.Click += delegate(object sender, EventArgs e) { ExitApplication(); };
                Controls.Add(exitButton);
            }

            public void AppendLog(string text)
            {
                if (IsDisposed) return;
                if (InvokeRequired)
                {
                    try { BeginInvoke(new LogDelegate(AppendLog), text); } catch { }
                    return;
                }
                _log.AppendText(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + text + Environment.NewLine);
                _log.SelectionStart = _log.TextLength;
                _log.ScrollToCaret();
            }

            public void HideToTray()
            {
                bool wasVisible = Visible;
                Hide();
                ShowInTaskbar = false;
                if (_tray != null && wasVisible)
                {
                    _tray.ShowBalloonTip(1500, "中文直输助手", "已隐藏到任务栏托盘，双击图标可恢复。", ToolTipIcon.Info);
                }
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                if (WindowState == FormWindowState.Minimized)
                {
                    WindowState = FormWindowState.Normal;
                    HideToTray();
                }
            }

            protected override void OnFormClosing(FormClosingEventArgs e)
            {
                base.OnFormClosing(e);
                if (!_exiting)
                {
                    e.Cancel = true;
                    HideToTray();
                }
            }
        }
    }
}
