# EtHeadTrack v1.2.0

首个公开版本：使用旧 Android 手机的陀螺仪控制 ETS2 游戏视角。

## 主要功能

- 原生 WPF 桌面端和 Android 手机端。
- USB ADB reverse 与局域网 Wi‑Fi 两种姿态通道。
- FreeTrack/TrackIR 兼容共享内存，约 125 Hz 输出。
- PC 端设置手机 50/100/200 Hz 采样率，并接收手机确认。
- 七种手机安装方向及实时 3D iPhone 16 Pro Max 风格姿态预览。
- 分轴范围校准、灵敏度、平滑、死区及三轴独立反向。
- 任意姿态自动专注，等待时间可在 1–15 秒内设置。
- 最高约 2°/秒、移动即暂停的无感自动居中。

## 下载

- `EtHeadTrack-1.2.0-Windows-x64.zip`：推荐的完整包，包含 Windows 程序、
  Android APK 和中文说明书。
- `EtHeadTrack-1.2.0-WPF.exe`：独立 Windows x64 程序。
- `EtHeadTrack-1.2.0.apk`：Android 安装包。
- `SHA256SUMS.txt`：SHA-256 校验值。

## 注意

- USB 模式需要 ADB；可安装 Android Platform Tools 或保留完整 scrcpy 目录。
- ETS2 需要系统中已经注册 FreeTrack/NPClient 客户端接口。
- Windows 程序为自包含 x64 单文件，不要求另装 .NET Desktop Runtime。
- APK 使用项目当前的调试签名构建，适合个人安装和测试。
