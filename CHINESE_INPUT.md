# 手机中文直输（本 fork 新增）

原版 Remote 通过标准蓝牙 HID 键盘协议发送按键，而 HID 键盘协议本身没有“发送任意 Unicode 文字”的标准方式。所以原版可以借助电脑端输入法敲拼音，却不能把手机输入法里的汉字直接发到电脑。

这个 fork 增加了一个可选的 **中文直输** 模式：

- 蓝牙键盘、鼠标、媒体控制仍然使用原来的 HID，无需电脑端软件。
- 需要把汉字、中文标点、emoji 等 Unicode 文本直接输入电脑时，在手机键盘面板点一下 **中**，手机就会通过同一局域网把文字发给一个很小的 Windows 助手。
- Windows 助手用 `SendInput(KEYEVENTF_UNICODE)` 把文字插入当前活动窗口，不依赖电脑端输入法，也不限于是哪个应用。

## 快速开始

1. 在电脑上运行 [`helper/BtRemoteChineseHelper.exe`](helper/BtRemoteChineseHelper.exe)。程序会打开一个控制台窗口，并显示本次连接的配对码和本机 IP。
   - 如果 Windows 防火墙询问是否允许网络访问，请只勾选 **专用网络（Private）**。
   - 这是未签名的自编译程序；如果不想运行二进制文件，可以用 [`helper/build-helper.cmd`](helper/build-helper.cmd) 从同目录的 C# 源码重新编译。
2. 让手机和电脑连接同一个 Wi-Fi（同一局域网，路由器不要开启“客户端隔离”）。
3. 手机照常通过蓝牙连接电脑，打开 Remote 的键盘面板（普通虚拟键盘）。
4. 点一下输入框左侧的 **中**。状态显示“中文直输已连接：电脑名”后，用手机自己的中文输入法打字。
5. 点发送图标，只发送文字；点输入法键盘上的“完成 / Done”，发送文字后再发送回车。
6. 再点一次 **中** 可断开中文直输，回到纯蓝牙 HID 模式。

电脑上的鼠标、键盘焦点需要位于你要输入文字的那个窗口。中文直输和蓝牙 HID 可以同时使用。

## 文件说明

- [`helper/BtRemoteChineseHelper.cs`](helper/BtRemoteChineseHelper.cs)：Windows 助手源码。
- [`helper/BtRemoteChineseHelper.exe`](helper/BtRemoteChineseHelper.exe)：已编译的 Windows 助手（需要 .NET Framework 4.x，Windows 10/11 自带）。
- [`patches/0004-chinese-input.patch`](patches/0004-chinese-input.patch)：Android 端的全部改动。
- [`.github/workflows/chinese-input-apk.yml`](.github/workflows/chinese-input-apk.yml)：自动测试、编译 debug APK，并上传构建产物。

## 工作方式

1. 点 **中** 后，App 在局域网 UDP `39877` 端口广播 `BTREMOTE_DISCOVER_V1`。
2. Windows 助手回复 TCP 端口、一次性随机配对码和电脑名；App 选取第一个响应的助手。
3. App 通过 TCP 把 `BTREMOTE1 <配对码> <UTF-8 文本的 Base64>` 发送给助手，助手用 `OK` 或 `ERR ...` 回复。
4. 助手把 Unicode 字符逐个用 `SendInput` 插入当前窗口。换行、Tab、退格分别映射为回车、Tab、退格。

配对码每次启动助手都会随机生成。协议是明文局域网通信，适合家庭/办公室可信 Wi-Fi，不要在不可信公共网络上使用。

## 已知限制

- 目前只提供 Windows 电脑端助手；macOS/Linux 仍可使用原来的 HID 输入（包括让电脑输入法接收拼音）。
- 如果目标应用以管理员身份运行，而助手没有以管理员身份运行，Windows 会阻止模拟输入；此时请以相同权限运行助手。
- 手机和电脑必须在同一局域网，且允许 UDP 广播和 TCP 入站。部分访客 Wi-Fi 或开启了 AP 隔离的路由器会拦截广播，这时无法自动发现。
- 该模式发送的是文字，不会触发电脑输入法的候选词界面；这是“直接插入文字”，不是“把手机输入法变成电脑输入法”。
- 当前构建为 debug 签名，方便直接侧载；如需上架或长期分发，请使用自己的 release 签名。

## 开发与验证

```shell
# Android 端
./build.sh
cd src
./gradlew testDefaultDebugUnitTest assembleDefaultDebug

# Windows 助手（在 Windows 上）
helper\build-helper.cmd
helper\BtRemoteChineseHelper.exe --dry-run
```

`ChineseInputProtocolTest` 覆盖 Unicode Base64 编码与发现包解析；helper 的 `--dry-run` 会打印收到的文本而不注入，便于排查网络问题。
