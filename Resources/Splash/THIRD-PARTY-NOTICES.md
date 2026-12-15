# 第三方素材与许可声明（启动动画）

本目录是 [dsh-startup-screen](https://github.com/6shenhonghong9/dsh-startup-screen)
（MIT License，© 沈宏宏）的**二次开发版本**，供「帝皇权杖δ-me13 社会救助管理系统」启动画面使用。
原始许可证全文见同目录 `UPSTREAM-LICENSE.txt`。

## 本仓库相对上游的改动

| 文件 | 改动 |
|---|---|
| `splash.js` | **2026-11-15 拆分为编排器**（逻辑移入 `core\*.js` 与 `scenes\*.js`，逐字迁移，播放时序与对外 API 不变）。原改动保留：① 移除上游 DeepSeek 鲸鱼 SVG 路径标识，改为本系统吉祥物 `img/mascot.png`；② 品牌块 / 终幕标识 / 页脚 / 元信息行改为 `window.__DSH_STARTUP__` 可配置；③ 音频素材加载路径由 Host 路由 `/dsh-startup/asset/` 改为同目录相对路径，**现优先读嵌入包 `core\anim-audio-assets.js`**；④ 五步序列的中文主字与日志改为本系统语境，**英文副标题未改**（与真声素材内容对齐）；⑤ 默认配置改为本系统文案，配置缺失时也不会露出第三方品牌。 |
| `core\anim-config.js` 等 7 个 | **新增（2026-11-15 拆分）**：核心引擎——配置/DOM/音效/台词/标题栏同步/时间线/统一收尾；逻辑自 `splash.js` 逐字迁移。 |
| `scenes\scene-*.js`（5 个） | **新增（2026-11-15 拆分）**：五幕场景（黑幕 / 洗白 / 档案底板 / **五步验证序列（含 STEPS 台词脚本）** / 终幕），启动动画与序列登录共用。 |
| `core\anim-audio-assets.js` | **生成文件（2026-11-15）**：`Scripts\prepare_splash_audio.ps1` 将 `audio\*.mp3` 转 base64 data URI 内嵌（mp3 零请求）。**素材字节未改，本文件与 `audio\` 内素材适用同一权利声明**；删除音频时同步删除本文件即可。 |
| `login.html` / `login.js` / `login.css` | **新增（2026-11-15 序列登录）**：整页 WebView 登录——复用 core/scenes，五步验证序列即登录流程，第 2 步嵌账号密码表单，认证结果由 MAUI 宿主桥回执驱动；失败回表单重试，故障回落后经典登录页。 |
| `scenes\scene-stardust.js`、`media\stardust.mp4` | **新增（2026-12-15 终幕前奏）**：五步验证走完、终幕 WELCOME 之前全屏淡入播放约 8 秒的「星尘闭眼」视频过场（启动动画与序列登录共用，`app.ini SplashVideo=0` 可关闭；`SplashSound=0` 时静音、`SplashSpeed` 同步到 `playbackRate`）。视频文件 `media\stardust.mp4` 取自 [muning0214/dsh-custom-splash](https://github.com/muning0214/dsh-custom-splash) 的 `assets/stardust.mp4`（1280×720 H.264/AAC，8.06s）——**该仓库 README 明确 `assets/` 动画片段不在 MIT 许可范围内，属第三方动画素材，版权归原作者所有，随仓库附带仅用于演示，公开分发或商用需自行替换为有权利的素材**。片中角色为社区二创的 DeepSeek「鲸鱼娘 / 大肥鱼」形象，**非 DeepSeek 官方形象**（社区仓库多标注为非商业 CC BY-NC-SA 4.0）。 |
| `splash.css` | 原样（仅注释保留）；2026-12-15 追加终幕前奏视频浮层 `.dsu-stardust*` 样式。 |
| `app.css` | 新增：铺满窗口、黑底兜底、揭幕底板与登录页同源。 |
| `bridge.js` | 新增：动画结束 / 脚本异常 → `newcosmos-splash://` 自定义协议通知 MAUI 宿主；**2026-11-15 扩展 `__NC_BRIDGE__` 双向通道**（web→host 结构化 `send`、host→web `dispatch/on`，序列登录用）。 |
| `splash.html` | 新增：挂载点与脚本顺序（结构沿用上游 `preview/index.html`，去掉设置面板与假界面；2026-11-15 起按 core/scenes 顺序引入）。 |
| `audio/*.mp3` | 台词 6 段 + 音效 2 段；2026-11-15 起运行时默认走嵌入包，本目录为生成来源。**2026-12-15：`line-6.mp3`（终幕欢迎语）先由本地 0.65 秒版「Welcome.」换回上游 `lib/assets/line-6.mp3` 的 3.73 秒自制落幕词**（上游 `AUDIO-FIELDS.md`：原片该句仅 0.34–0.63 秒，过短，故用 XTTS-v2 克隆合成的落幕词替换，MP3 192kbps，电平与其余五句同档）；随后按使用方要求裁掉后半句原片品牌名（原句为「Welcome to use DeepSeek Harness」，裁至约 1.62 秒只留「Welcome to use」）；**最终版改为自生成的「Welcome to New Cosmos.」**：用 edge-tts（Microsoft Edge 在线 TTS，`en-US-AriaNeural`，语速 -8%）合成，裁掉首尾空白至 1.98 秒、整体 -3.5dB 对齐其余台词，192kbps 重编码为 `audio\line-6.mp3`，并用 `Scripts\prepare_splash_audio.ps1` 重新生成 `core\anim-audio-assets.js`。旧版（0.65 秒原版、3.74 秒上游原样版、1.62 秒「Welcome to use」裁剪版）均留在 `backup\…_启动动画加星尘闭眼\Resources\Splash\audio\` 备查。另：第 3~4 步标识下方的虚线装饰 `.dsu-dots` 已改为显示文本「Welcome to NewCosmos」（`core\anim-dom.js` + `splash.css`）。 |

## 权利与风险提示（来自上游 README，务必知悉）

1. 上游的 MIT 许可**仅覆盖作者原创的代码与文案**；
2. 上游 README 明确说明：视觉风格参考自动画作品，**音频素材（人声与音效）取自第三方视频，
   相关权利归原权利人所有，未获得任何授权或背书**；其中 `line-6.mp3`（3.73 秒自制落幕词）
   据上游 `AUDIO-FIELDS.md` 为 XTTS-v2 克隆合成，生成模型遵循 CPML（非商用）条款；
3. 上游 README 声明**未授权任何商业用途**，二次创作与商业使用的风险由使用者自行承担。

本系统的处理方式：

- 代码与文案：可依 MIT 使用，保留上游署名（见上表与 `UPSTREAM-LICENSE.txt`）；
- 品牌：文字品牌已全量替换为本系统文案，不再出现 DeepSeek / Harness 品牌字样与上游标识；
  仅 `media\stardust.mp4` 这段第三方二创视频可能含社区「鲸鱼娘 / 大肥鱼」形象（非 DeepSeek 官方形象），
  不在 MIT 授权范围内；
- 音频：按使用方决定打包原 mp3，**可通过 `config/app.ini` 的 `SplashSound=0` 一键静音**，
  以便在需要时以纯视觉方式分发；
- 终幕前奏视频：按使用方决定打包 `media\stardust.mp4`（第三方 AI 生成素材，不在 MIT 许可内，见上表）；
  **可通过 `config/app.ini` 的 `SplashVideo=0` 一键跳过**，或删除 `Resources/Splash/media/` 下的该文件
  （脚本检测不到视频会自动跳过、直接进入终幕），以便在需要时以不含第三方视频的方式分发；
- 若权利方提出异议，删除 `Resources/Splash/audio/` 并把 `SplashSound=0` 即可完全去除音频，
  动画其余部分不受影响（脚本在素材缺失时会自动退回 WebAudio 合成音效）；
  视频同理：删除 `media\stardust.mp4` 并把 `SplashVideo=0` 即可完全去除该段，终幕与其余动画不受影响。
