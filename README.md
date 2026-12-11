# 近传（JinChuan）

一个面向 **Windows + Android** 的轻量级设备互传与对话小工具，支持同一局域网直连、异地组网直连，以及通过 Cloudflare 隧道跨网络传输，并在应用层提供端到端加密（E2EE）。

> **写在前面**
>
> 市面上已经有不少非常成熟且优秀的跨设备传输工具（例如 [LocalSend](https://localsend.org/)、[KDE Connect](https://kdeconnect.kde.org/) 等）。「近传」最初只是为了满足自己平时在电脑和手机之间随手传文字、截图和文件的小需求，边用边改慢慢攒出来的一个学习与自用项目。
>
> 代码和界面细节都还有不少粗糙的地方，开源出来主要是做个记录，如果刚好能帮到有相似习惯的朋友，或者能收到大家的批评、建议与 PR，会非常开心。

---

## 界面预览

![桌面端主界面预览](docs/preview-desktop.png)

<details>
<summary>查看启动界面预览</summary>

![桌面端启动界面](docs/preview-splash.png)

</details>

---

## 目前实现了什么

- **对话式文字与文件互传**：类似消息流的交互，支持双向收发文字、图片与任意文件（单文件上限 4 GB）。
- **端到端加密（应用层）**：
  - 配对时通过 **ECDH (P-256) + HKDF-SHA256** 协商 256 位会话密钥，两端独立计算并核对 **6 位防中间人核对码（SAS）**；
  - 聊天记录同步、消息发送、文件名、文件流与缩略图均使用 **AES-256-GCM** 加密传输；
  - 走外网隧道时服务端强制校验端到端加密，中继节点无法读取聊天内容、文件名或文件本体；
  - 详见 [SECURITY.md](SECURITY.md)。
- **多种连接方式**：
  - **同一 Wi-Fi 局域网直连**：每台电脑本地生成独立 RSA-3072 自签证书，手机扫码绑定完整 SHA-256 指纹；
  - **免重复扫码自动重连**：首次核对批准后两端记住信任关系（安卓端通过 Android Keystore 硬件密钥保护），同局域网下支持隐身 UDP 发现自动找回电脑；
  - **跨网络（Cloudflare 隧道）**：支持免费临时隧道（含 429 限流提示与自动重试）以及自备 Cloudflare Zero Trust 固定隧道 Token；
  - **兼容异地组网**：自动识别并放行 `100.64.0.0/10` 组网网卡（如 Tailscale 等），保持证书指纹校验。
- **日常顺手的小细节**：
  - Windows 端：支持文件拖拽发送、`Ctrl+V` 直接粘贴截图/文件、气泡内图片缩略图与大图查看器（含 EXIF 方向校正）、传输进度与取消、最小化到系统托盘、自动跳过 Clash/VPN TUN 虚拟网卡。
  - Android 端：纯原生 Java + ZXing，无重型第三方框架（编译后约 620 KB）；支持接入系统「分享到近传」、气泡内图片预览、Android 10+ 图片一键存到系统相册（`Pictures/近传`）。

---

## 坦诚说明：目前的局限与不足

在决定是否使用或参考前，希望你先了解这些当前存在的不足：

1. **平台覆盖有限**：目前仅支持 **Windows (x64)** 和 **Android (8.0+ / API 26+)**，暂不支持 iOS、macOS 或 Linux。
2. **尚未经过第三方专业安全审计**：虽然在实现时尽量遵循了标准的加密原语和安全边界设计，但毕竟是个人项目，难免存在考虑不周之处。**如涉及高度机密或商业合规场景，请优先选择经过广泛社区与专业机构审计的成熟工具。**
3. **桌面 UI 较为朴素**：桌面端采用 .NET Framework 原生 WinForms 自绘，受限于技术栈，在高分屏缩放细腻度和动效流畅度上不如现代跨平台框架。
4. **外网免费隧道受限于网络环境**：Cloudflare 免费临时隧道对共享出口 IP 容易触发 `429` 限流且有单请求大小限制；大文件建议在局域网或搭配异地组网 / 固定隧道使用。
5. **维护精力有限**：项目以自用与学习为主，响应和迭代速度可能比较慢，敬请谅解。

---

## 下载与试用

如果你只想先试试看，可以直接前往 [Releases 页面](https://github.com/xkujoqotaro-byte/jinchuan/releases) 下载对应版本的预编译包（附 `SHA256SUMS.txt`）：

- **Windows 端**：下载 `JinChuan-Desktop-*-win-x64.exe` 直接双击运行即可（默认在同目录或 D 盘保存数据，无需安装）。
  - *说明*：个人项目未购买商业代码签名证书，Windows SmartScreen 可能会弹出「未知发布者」提示；如果你对预编译文件不放心，非常建议直接查看源码并按下方步骤自行构建。
  - 如需使用「外网访问」，请从 [Cloudflare 官方 Releases](https://github.com/cloudflare/cloudflared/releases) 下载 `cloudflared-windows-amd64.exe`，重命名为 `cloudflared.exe` 放在桌面端 EXE 同目录下。
- **Android 端**：下载 `JinChuan-Android-*.apk` 安装即可（Android 8.0+，仅申请网络与相机权限）。

---

## 目录结构

```text
.
├── backend/              # Python 本地加密服务、E2EE、隧道与局域网发现
│   ├── main.py           # 启动入口、网卡选择、数据目录 ACL 锁定
│   ├── server.py         # HTTPS 服务端、配对/重连、文件存储与 E2EE 校验
│   ├── e2ee.py           # ECDH P-256 / HKDF-SHA256 / SAS / AES-256-GCM 流式加密
│   ├── tls.py            # 本机独立 RSA-3072 证书生成
│   ├── tunnel.py         # Cloudflare 临时/固定隧道管理 + Windows Job Object 托管
│   ├── discovery.py      # 局域网隐身 UDP 发现
│   └── native_pipe.py    # 仅限当前 Windows SID 的并发命名管道桥接
├── desktop/              # Windows 原生客户端与打包脚本
│   ├── Launcher.cs       # 单实例唤回、嵌入式运行时加载、启动页调度
│   ├── DesktopClient.cs  # 主界面、系统托盘、拖拽/粘贴、缩略图与隧道设置弹窗
│   ├── near.ico          # 应用图标
│   └── build.py          # 单文件 EXE 构建脚本
├── android/              # Android 原生 Java 客户端（无 Gradle 也可直接编译）
│   ├── AndroidManifest.xml
│   ├── src/com/jinchuan/app/
│   │   ├── E2eeCrypto.java   # 纯 Java 端到端加密实现（与 Python 端互通）
│   │   └── MainActivity.java # 扫码配对、自动重连、系统分享接收、相册保存与对话界面
│   └── build.py          # 基于 JDK + Android build-tools 的轻量打包脚本
├── tests/                # 自动化测试
│   ├── security_check.py     # 安全边界、限流、CSRF、目录穿越与吊销测试
│   ├── v2_backend_check.py   # 自动重连、UDP 隐身发现、并发管道、Job Object、429 诊断测试
│   ├── e2ee_interop_check.py # Python ↔ Java 真机密码学互操作与外网强制 E2EE 测试
│   ├── E2eeJavaProbe.java    # 被互操作测试调用的 Java 端探测程序
│   └── VisualUiCheck.cs      # WinForms 交互、中文输入法保护、窄窗与长列表渲染测试
├── docs/                 # 文档预览截图
├── SECURITY.md           # 安全架构与端到端加密协议说明
└── LICENSE               # MIT 开源协议
```

---

## 运行测试

依赖 Python 3.10+ 及 `cryptography`（`pip install cryptography qrcode`）：

```bash
# 1. 安全边界与访问控制测试
python tests/security_check.py

# 2. 自动重连、隐身发现、并发管道与隧道诊断测试
python tests/v2_backend_check.py

# 3. Python <-> Java 端到端加密互操作测试（需要本机有 JDK 11+，或设置 JAVA_HOME）
python tests/e2ee_interop_check.py
```

---

## 本地构建

### 1. Windows 桌面端
需要 Windows x64、.NET Framework 4.x（系统自带 `csc.exe`）与 Python 3.10+（安装了 `cryptography` 与 `qrcode`）：

```bash
python desktop/build.py --output dist/近传桌面版.exe
```

如需使用「外网访问」功能，请自行从 [Cloudflare 官方仓库](https://github.com/cloudflare/cloudflared/releases) 下载 `cloudflared.exe` 放在 `近传桌面版.exe` 同目录下。

### 2. Android 客户端
需要 JDK 17+、Android SDK（`platforms/android-35` 与 `build-tools`）以及 `zxing-core` jar 包（参考 `android/build.py` 顶部环境变量说明）：

```bash
python android/build.py
```

首次构建会在 `android/` 下自动生成你自己的本地签名密钥 `release.jks`（已被 `.gitignore` 忽略，请勿提交到公开仓库）。

---

## 致谢与许可

- 扫码识别使用 [ZXing](https://github.com/zxing/zxing)
- 密码学原语基于 Python [`cryptography`](https://github.com/pyca/cryptography) 与 Android / JDK 标准库
- 外网隧道可选搭配 [cloudflared](https://github.com/cloudflare/cloudflared)

本项目采用 [MIT License](LICENSE) 开源。如果你发现任何安全隐患、Bug 或有更好的实现思路，非常欢迎提交 Issue 或 Pull Request！
