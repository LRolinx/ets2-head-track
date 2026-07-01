# ETS2 手机陀螺仪头部跟踪：中文用户说明书

适用版本：1.2.0

本程序把 Android 手机的旋转传感器变成《欧洲卡车模拟 2》的头部跟踪输入。
手机姿态可通过 USB 或局域网 Wi‑Fi 发送到 Windows，桌面端再通过
FreeTrack/TrackIR 兼容接口交给游戏。

## 1. 使用前准备

### Windows

- Windows 10/11 x64。
- 《欧洲卡车模拟 2》。
- 已安装并注册的 FreeTrack/NPClient 游戏接口。可以保留原 HeadTrack 或
  FreeTrack 的客户端 DLL，但运行本程序时必须关闭原 HeadTrack 主程序，
  否则两者会同时写入姿态。
- USB 模式还需要 ADB。推荐安装 Android Platform Tools，或保留完整的
  scrcpy 目录。`adb.exe` 可位于程序旁、系统 `PATH`、`ANDROID_HOME` 的
  `platform-tools` 目录，或常见 Android SDK 目录中。

Windows 发布包是自包含 x64 程序，不要求另装 .NET Desktop Runtime。

### Android 手机

- Android 6.0 或更高版本。
- 具有陀螺仪或旋转矢量传感器。
- USB 模式需要开启“开发者选项 → USB 调试”。
- Wi‑Fi 模式需要手机与电脑位于同一局域网。

## 2. 下载内容

在 GitHub Release 页面下载：

- `EtHeadTrack-1.2.0-Windows-x64.zip`：推荐，包含 Windows 程序、APK 和本说明书。
- `EtHeadTrack-1.2.0-WPF.exe`：仅 Windows 程序。
- `EtHeadTrack-1.2.0.apk`：仅 Android 安装包。
- `SHA256SUMS.txt`：下载文件校验值。

解压 Windows 完整包后，不要直接在压缩包内运行 EXE。

## 3. 第一次安装

1. 在手机开启开发者选项和 USB 调试。
2. 用数据线连接手机，解锁屏幕并允许这台电脑进行 USB 调试。
3. 启动 `EtHeadTrack-1.2.0-WPF.exe`。
4. 点击“安装 / 更新手机端”安装 APK。
5. 如果程序提示未找到 ADB，请安装 Android Platform Tools，或把完整的
   `platform-tools`/scrcpy 文件放到固定目录并将其加入 `PATH`。

也可以直接把 APK 传到手机上手动安装。

## 4. USB 连接

USB 模式延迟最低，建议优先使用。

1. 手机与电脑保持数据线连接。
2. Windows 端点击“连接 USB 手机”。
3. 程序会执行 ADB reverse，把手机的 `127.0.0.1:4242` 映射到电脑。
4. 手机应用会自动打开，Windows 状态显示“已连接”即表示成功。

USB 姿态数据不会经过路由器或互联网。

## 5. Wi‑Fi 连接

1. 确保手机和电脑连接到同一路由器。
2. Windows 端勾选“允许 Wi‑Fi 局域网连接”。
3. Windows 防火墙询问时，只允许“专用网络”。
4. 在手机填写 Windows 端显示的电脑 IP 和 6 位配对码。
5. 点击手机端“使用 Wi‑Fi”。

配对码会保存在本机。Wi‑Fi 只监听局域网 TCP 端口 `4242`，不会把姿态上传到
互联网。若追求最低延迟，仍建议使用 USB；使用 Wi‑Fi 时优先选择信号良好的
5 GHz 网络。

## 6. ETS2 设置

1. 关闭原 HeadTrack、OpenTrack 或其他会写入 FreeTrack 的程序。
2. ETS2 配置文件中确认存在：

   ```text
   uset g_trackir "1"
   ```

3. 保持本程序运行，再启动 ETS2。
4. Windows 端“游戏接口”应显示已注册，“游戏读取”应显示 ETS2 正在读取。

若“游戏接口”显示未注册，说明系统中缺少 FreeTrack/NPClient 客户端 DLL 或
注册表路径。本项目不分发第三方专有 DLL，请先安装兼容的 FreeTrack/TrackIR
接口。

## 7. 手机放置方向

“手机安装方向”支持：

- 竖直、竖屏、屏幕朝前。
- 竖直、竖屏、屏幕朝后。
- 竖直、横屏、手机顶部朝左。
- 竖直、横屏、手机顶部朝右。
- 竖直、竖屏倒置。
- 平放、屏幕朝上。
- 平放、屏幕朝下。

3D iPhone 16 Pro Max 风格预览会同步显示正面、背面、横屏和平放状态。绿色
标记代表屏幕正面和手机顶部，背面三摄用于帮助辨认方向。

切换安装方向后应重新居中；若某一轴相反，可单独勾选偏航、俯仰或侧倾反向。

## 8. 日常居中与范围校准

### 手动居中

让头部或手机保持日常正中姿势，点击“居中”或按全局快捷键 `F9`。手动居中会
立即生效。

### 分轴范围校准

点击“中心 + 分轴范围校准”，按提示依次记录中心、左、右、上、下。程序会
计算偏航和俯仰的方向及独立增益。

不需要使用左上、右上、左下、右下四个角点。角点适合二维眼动映射，陀螺仪
输出的是三维旋转，分轴校准更准确。

## 9. 自动专注点与无感居中

“自动专注点”默认开启：

1. 在任意方向保持姿态。
2. 四元数总摆动不超过约 2°。
3. 稳定达到设定时间后，该姿态簇的四元数中心成为新专注点。

“专注时间”可设置为 1–15 秒，步进 0.5 秒，默认 3 秒。修改后立即影响正在
进行的稳定计时，并会保存到本机。

自动居中不会突然把画面拉回零点，而是以最高约 2°/秒、限制加速度的方式缓慢
吸收偏差。检测到头部重新移动约 2.5°时会立即冻结校正，等下一次稳定后继续。
范围校准期间自动专注会暂停。

如果希望完全由自己控制，可取消勾选“自动专注点”。

## 10. 参数建议

### 手机采样率

- 50 Hz：省电、温度较低。
- 100 Hz：推荐，流畅度和功耗较均衡。
- 200 Hz：请求传感器最高速率，实际频率取决于硬件，功耗和发热更高。

PC 端修改采样率后会自动下发给新版手机端，手机确认后状态文字会变绿。

### 灵敏度

控制手机旋转与游戏视角旋转的比例。建议从 100% 开始，按游戏中的实际视野
逐步增加。

### 平滑

数值越高越稳定，但延迟越大。建议从 15–25 开始；若仍有细小抖动再逐步提高。

### 死区

死区会忽略小角度运动。追求细腻响应时建议设为 0–0.3°；若画面在静止时轻微
抖动，可少量增加。

## 11. 常见问题

### Windows 显示“未找到 ADB”

- 安装 Android Platform Tools 或 scrcpy。
- 确认 `adb.exe` 及其依赖位于同一目录。
- 把 platform-tools 加入系统 `PATH`，然后重新启动程序。

### 手机未连接

- 解锁手机并重新确认 USB 调试授权。
- 换用支持数据传输的 USB 线。
- 执行 `adb devices`，确认设备状态为 `device` 而不是 `unauthorized`。
- Wi‑Fi 模式检查 IP、配对码、防火墙和路由器客户端隔离设置。

### ETS2 没有读取姿态

- 关闭其他 HeadTrack/OpenTrack 进程。
- 确认 `uset g_trackir "1"`。
- 检查 Windows 端“游戏接口”是否已注册。
- 先连接手机并居中，再启动 ETS2。

### 画面不够流畅

- 先把死区设为 0、平滑设为 0，排除参数影响。
- 确认手机实际传输率接近目标值。
- USB 模式通常比拥挤的 Wi‑Fi 更稳定。
- 100 Hz 往往比不稳定的 200 Hz 更顺滑。

### 自动专注不触发

- 检查功能是否勾选。
- 保持姿态的总摆动需小于约 2°。
- 等待完整的设定时间。
- 自动专注刚完成后，需要先明显移动才能重新待命。

## 12. 数据与隐私

- 姿态数据只在 USB 本机通道或局域网内传输。
- 程序不连接云端，也不上传传感器数据。
- Wi‑Fi 使用 6 位配对码阻止未配对客户端写入姿态。
- Windows 设置与配对码保存在程序目录，不应提交到公共仓库。

## 13. 从源码构建

Android：

```powershell
$env:ANDROID_HOME = "$env:LOCALAPPDATA\Android\Sdk"
cd android
.\gradlew.bat assembleDebug
```

Windows：

```powershell
dotnet publish .\windows\EtHeadTrack\EtHeadTrack.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true
```

在仓库根目录运行 `build.ps1` 会构建两端并整理到 `dist`。
