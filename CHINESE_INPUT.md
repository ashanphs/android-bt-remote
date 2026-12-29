# 手机中文直输（本 fork 新增）

原版 Remote 通过标准蓝牙 HID 键盘协议发送按键，而 HID 键盘协议本身没有“发送任意 Unicode 文字”的标准方式。所以原版可以借助电脑端输入法敲拼音，却不能把手机输入法里的汉字直接发到电脑。

这个 fork 增加了一个可选的 **中文直输** 模式：

- 蓝牙键盘、鼠标、媒体控制仍然使用原来的 HID，无需电脑端软件。
- 打开手机键盘面板后会自动连接电脑上的 Windows 助手，不需要再点 **中**；输入文字后点发送，汉字、中文标点、emoji 等 Unicode 文本会通过同一局域网发给助手。
- Windows 助手用 `SendInput(KEYEVENTF_UNICODE)` 把文字插入当前活动窗口，不依赖电脑端输入法，也不限于是哪个应用。

## 快速开始

1. 双击运行 [`helper/BtRemoteChineseHelper.exe`](helper/BtRemoteChineseHelper.exe)。程序**直接隐藏到任务栏托盘**，不弹出控制台或面板，只出现启动提示和托盘里的蓝色“中”图标。需要查看配对码或状态时，双击托盘图标打开小面板；点“隐藏到托盘”或右上角关闭会收回托盘，托盘菜单也可退出或复制配对码。
   - 如果 Windows 防火墙询问是否允许网络访问，请只勾选 **专用网络（Private）**。
   - 这是未签名的自编译程序；如果不想运行二进制文件，可以用 [`helper/build-helper.cmd`](helper/build-helper.cmd) 从同目录的 C# 源码重新编译。
2. 让手机和电脑连接同一个 Wi-Fi（同一局域网，路由器不要开启“客户端隔离”）。
3. 手机照常通过蓝牙连接电脑后，直接打开 Remote 的键盘面板（普通虚拟键盘）。面板打开时会自动查找并连接托盘助手，状态显示“中文直输已自动连接：电脑名”后，用手机自己的中文输入法打字即可。
4. 点发送图标，只发送文字；点输入法键盘上的“完成 / Done”，发送文字后再发送回车。
5. 如果自动查找失败，可以点键盘面板里的 **中** 手动重试；连接成功后再点 **中** 可断开，回到纯蓝牙 HID 模式。切换到左侧的“直接输入”图标也会暂停使用中文直输。

电脑上的鼠标、键盘焦点需要位于你要输入文字的那个窗口。中文直输和蓝牙 HID 可以同时使用。

## 文件说明

- [`helper/BtRemoteChineseHelper.cs`](helper/BtRemoteChineseHelper.cs)：Windows 托盘助手源码（WinForms，无控制台窗口，默认后台驻留托盘）。
- [`helper/BtRemoteChineseHelper.exe`](helper/BtRemoteChineseHelper.exe)：已编译的 Windows 托盘助手（需要 .NET Framework 4.x，Windows 10/11 自带）。重复双击不会弹出端口冲突窗口，而是唤醒正在运行的托盘面板。
- [`patches/0004-chinese-input.patch`](patches/0004-chinese-input.patch)：Android 端的全部改动。
- [`.github/workflows/chinese-input-apk.yml`](.github/workflows/chinese-input-apk.yml)：自动测试、编译并压缩混淆后的 release APK，并上传构建产物。

## 工作方式

1. 手机键盘面板一打开，App 就自动在局域网 UDP `39877` 端口广播 `BTREMOTE_DISCOVER_V1`，无需先点 **中**。
2. Windows 助手回复 TCP 端口、一次性随机配对码和电脑名；App 选取第一个响应的助手。
3. App 通过 TCP 把 `BTREMOTE1 <配对码> <UTF-8 文本的 Base64>` 发送给助手，助手用 `OK` 或 `ERR ...` 回复。
4. 助手把 Unicode 字符逐个用 `SendInput` 插入当前窗口。换行、Tab、退格分别映射为回车、Tab、退格。

配对码每次启动助手都会随机生成。协议是明文局域网通信，适合家庭/办公室可信 Wi-Fi，不要在不可信公共网络上使用。

## 已知限制

- 目前只提供 Windows 电脑端助手；macOS/Linux 仍可使用原来的 HID 输入（包括让电脑输入法接收拼音）。
- 如果目标应用以管理员身份运行，而助手没有以管理员身份运行，Windows 会阻止模拟输入；此时请以相同权限运行助手。
- 手机和电脑必须在同一局域网，且允许 UDP 广播和 TCP 入站。部分访客 Wi-Fi 或开启了 AP 隔离的路由器会拦截广播，这时无法自动发现。
- 该模式发送的是文字，不会触发电脑输入法的候选词界面；这是“直接插入文字”，不是“把手机输入法变成电脑输入法”。
- 当前 CI 用 Android SDK 自带的 debug keystore 为 release 包签名，以方便直接侧载；这是公开测试密钥，不适合正式分发。如果未来 CI 换机器重新生成 debug keystore，旧 APK 需要先卸载再安装。长期分发请使用自己的 release 签名和密钥库。
- Debug 构建关闭了 R8 压缩和资源收缩，dex 未压缩，体积约 74 MB；CI 产出的 release 构建启用了混淆/资源收缩，体积会明显减小。

## 开发与验证

```shell
# Android 端
./build.sh
cd src
./gradlew testDefaultDebugUnitTest assembleDefaultDebug

# Windows 助手（在 Windows 上）
helper\build-helper.cmd
helper\BtRemoteChineseHelper.exe --show --dry-run
```

`ChineseInputProtocolTest` 覆盖 Unicode Base64 编码与发现包解析；默认双击助手会直接隐藏在托盘，`--show` 可在调试时打开面板，`--dry-run` 只在面板日志里记录收到的文本而不注入，便于排查网络问题。
