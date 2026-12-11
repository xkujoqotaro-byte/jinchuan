# 安全设计与隐私说明（Security）

本文档如实说明「近传（JinChuan）」当前的安全架构、端到端加密协议细节，以及已知边界，欢迎安全研究者和开发者审阅指正。

---

## 1. 传输与身份校验模型

| 连接模式 | 传输层 | 身份校验 | 应用层 E2EE |
| --- | --- | --- | --- |
| 同一 Wi-Fi / 异地组网 | 直连 HTTPS（每台电脑独立生成的 RSA-3072 自签证书） | 手机端固定校验完整 64 位 SHA-256 证书指纹（Cert Pinning） | 启用（AES-256-GCM） |
| Cloudflare 隧道（外网） | HTTPS（系统 CA 校验） | 扫码一次性配对令牌 + 电脑端人工核对 6 位 SAS 码批准 | **强制启用**（中继不可见明文，拒绝明文请求） |

---

## 2. 应用层端到端加密协议（JinChuan E2EE v1）

具体实现见 [backend/e2ee.py](backend/e2ee.py) 与 [android/src/com/jinchuan/app/E2eeCrypto.java](android/src/com/jinchuan/app/E2eeCrypto.java)。

### 2.1 密钥协商与防中间人核对（SAS）
1. 手机扫码后生成临时 **NIST P-256** 密钥对，将 X.509 SPKI DER 公钥（`clientPubKey`）随配对请求发出。
2. 电脑端生成临时 **NIST P-256** 密钥对，返回公钥（`serverPubKey`）。
3. 双方各自执行 **ECDH** 得到共享密钥，再通过 **RFC 5869 HKDF-SHA256** 派生 256 位会话密钥 `e2eeKey`：
   - `salt = SHA256(utf8(pair_token))`
   - `info = "jinchuan-e2ee-v1"`
4. 双方独立计算 **6 位防中间人核对码（SAS）**：
   - `SHA256("jinchuan-sas-v1|" || host_pub_der || client_pub_der || request_id)` 取前 4 字节大端无符号整数对 `1,000,000` 取模。
   - 若中继节点或中间人在配对时篡改任意一方公钥，两端显示的 6 位核对码将不一致，用户可立即拒绝连接。
5. `e2eeKey` 协商完成后**永不以明文在网络中传输**。

### 2.2 零泄露自动重连
- 已信任设备重连时（`POST /api/reconnect`），手机发送时间戳与随机 Nonce 的 HMAC 证明：`HMAC-SHA256(e2eeKey, "jinchuan-reconnect-v1|" + deviceId + "|" + ts + "|" + nonce)`。
- 服务端校验 180 秒时间窗与防重放 Nonce 缓存，并限制单 IP 失败次数（每分钟最多 8 次）。外网隧道连接强制拒绝原始凭据明文重连。

### 2.3 消息与文件流加密
- **对话列表与文字消息**：使用 **AES-256-GCM**（12 字节随机 Nonce + 128 位认证标签 + 上下文 AAD `"state"` / `"msg"`）整体封装，中继节点看不到聊天文字、消息列表或文件名。
- **文件上传与下载（`JCE1` 分块流格式）**：
  - 魔数头 `JCE1` + 加密后的元数据块（隐藏真实文件名与大小，AAD `"file-meta"`）；
  - 文件本体按 256 KiB 分块逐块 AES-256-GCM 加密，每块独立 12 字节随机 Nonce，AAD 绑定 8 字节大端块序号（`"file-chunk-" || uint64_be(seq)`）防止乱序、删块或篡改；
  - 末尾以 0 长度标记结束并校验总解密字节数与元数据声明严格一致；
  - 上传请求 URL 不携带真实文件名（`POST /api/upload?e2ee=1`），下载响应头使用不透明占位名（`encrypted.bin`）。

---

## 3. 本机隔离与数据清理

- **Windows 本机权限**：数据目录通过 `icacls` 移除继承权限，仅允许当前 Windows 用户 SID 与 `SYSTEM` 访问；桌面 UI 与后端通过带 SDDL 仅限当前 SID 的本机 NamedPipe 通信，并设置 `PIPE_REJECT_REMOTE_CLIENTS`。
- **Android 密钥保护**：端到端密钥与设备凭据通过 `AndroidKeyStore` 硬件级 AES-256-GCM 密钥封装后保存，应用关闭系统备份（`android:allowBackup="false"`）并禁止明文 HTTP（`android:usesCleartextTraffic="false"`）。
- **临时文件清理**：粘贴截图产生的暂存目录在启动与退出时自动清空；中断的上传暂存超过 1 小时自动回收；安卓端临时缓存文件在启动时自动清理。
- **防伪造本机身份**：服务端拒绝任何携带 `CF-Connecting-IP` / `CF-Ray` 头的请求获取本机 `host` 权限。

---

## 4. 已知边界与诚实说明

- **本机静态存储为明文文件**：为了方便桌面端直接保存与读取，文件与聊天记录落在电脑本地数据目录时依赖操作系统用户权限隔离（`icacls`），未对本地磁盘数据库做二次口令加密；若电脑本身被他人物理登录或植入木马，本机历史记录不具防线。
- **元数据流量特征**：使用外网隧道时，Cloudflare 仍可观察到连接时间、加密后的数据总大小与请求频率（无法看到具体文字、文件名与文件内容）。
- **未经第三方专业审计**：如发现任何安全缺陷或实现漏洞，请通过 GitHub Issue 或私信反馈，非常感谢！
