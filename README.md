# Monika · 莫妮卡桌宠

一款用中文聊天的 Windows 桌面伴侣。点击右下角的莫妮卡就能对话，她会根据聊天内容改变表情，也能记住你的称呼、朗读回复。

**第一版只提供源码。** 无需 API 密钥或角色素材即可启动，默认用颜文字显示七种心情。没有配置对话模型时，只支持问候、简单安慰和称呼记忆等本地回复。

## 快速开始

准备 Windows 10 或 11（64 位）、[Node.js](https://nodejs.org/) 22.12 或更高版本、.NET Framework 4.8 和 Windows PowerShell 5.1。

```powershell
git clone https://github.com/Twinkle204/monika.git
cd monika
.\start.bat
```

也可以下载 ZIP，解压后双击 `start.bat`。首次启动会自动编译桌面程序并创建 `.env`，无需运行 `npm install`。

试着输入「以后叫我小林」「我叫什么名字」或「你真可爱」。

| 想做什么 | 操作 |
| --- | --- |
| 聊天或移动桌宠 | 点击打开聊天，按住拖动 |
| 说话或打断朗读 | 按住 F8 说话，松开发送，按 F9 打断 |
| 查看或清空记忆 | 在聊天窗口打开「记忆与设置」 |
| 隐藏或退出 | 右键系统托盘图标 |

## 按需配置

编辑根目录的 `.env`，从托盘退出后重新启动。完整选项见 [配置模板](.env.example)。

- **自由对话**　填写 `LLM_BASE_URL`、`LLM_MODEL` 和 `LLM_API_KEY`。接口需支持流式 `/chat/completions`。地址填到版本前缀，例如 `https://api.example.com/v1`。
- **语音**　朗读默认使用 Windows 中文语音，设 `TTS_PROVIDER=off` 可关闭。语音输入需配置 `STT_*` 接口或本地 Whisper。
- **自定义外观**　把自己的透明立绘放在 `character/neutral.png`，重启即可。仓库保留了专用 Live2D 渲染代码，模型、贴图和 Cubism Core 需另备。转头、视线和发辫动作依赖特定模型的网格与图层。

## 隐私

- 对话和摘要保存在本机 `data/memory.json`。使用外部对话或语音服务时，对应的对话上下文、录音或朗读文本会发送到所配置的服务。
- 「看屏幕」默认关闭。配置 `VISION_*` 并开启后，程序会定期把鼠标所在屏幕的截图发送给视觉服务，识别出的内容也可能进入对话。处理敏感信息前请暂停。
- 请将密钥只写入本地 `.env`。仓库默认忽略个人配置、记忆、日志、模型和图片。

## 开发

[桌面界面](renderer/companion/ui) 使用 C# 和 WPF，[本地服务](renderer/companion/services) 使用 Node.js，二者通过标准输入输出通信。

运行 `node --test renderer/companion/tests/*.test.cjs` 检查服务逻辑。未安装模型时会跳过模型测试。运行 `.\start.bat --smoke` 检查桌面交互，需要本机中文语音。
