# Compositor Agent Teams 试验

使用现有 DeepSeek Harness 调度。Compositor 负责独立工程、画面预览、编辑、合稿和导出。镜头制作与成片复检有各自的 [制作 Skill](../skills/compositor-shot/SKILL.md) 和 [审片 Skill](../skills/compositor-review/SKILL.md)。

## 成片制作与验收

[领队 Skill](../skills/compositor-produce/SKILL.md)定义成片交付时谁负责取舍和复审。派活前把参考、项目约束和质量样片给到团队。队员可自行选择制作手段，领队负责检查走样的镜头、补齐资产、安排返工和挑选交付版本。给用户看的是团队内部审片后的最佳成片。

用同一时间码记录关键构图、运动、受光和切点。Compositor 的 editor_media export 可以只导出 inFrame 到 outFrame，便于看原速动作和音画节拍。项目验收单独检查完整解码、音轨和工程可编辑性。视觉验收由实际看过画面的评审完成，并保留问题时间码和处理结果。制作、审片、返工和导出分别记录墙钟时间。

DSH 的生图和视觉输入能力随配置而变。实际交付前验证队员能看到什么。本机的外部工具可以供应新素材。队员按需要发具体素材请求，通过现有 MCP 导入。HTML 适配脚本是可选入口，团队可直接送交独立 .comp 或先使用其他工具制作。

独立复刻试跑只向制作者提供原片、单件素材、通用制作 Skill、文件归属、编辑器和输出限制、不可复用参考像素的规则、时间盒及通用交付步骤。领队的逐镜头 beat sheet、观察到的场次顺序、颜色值、字幕文本、姿势解释、素材归属判断、逐镜头质量清单、缺图诊断、返工意见和验收清单都留在领队侧，避免制作者照抄一份预先写好的答案。

视频参考先通过统一审片板拆成按时间排列的详细帧组：

    python Windows/tools/reference-board.py `
      --reference <reference-video> `
      --output <reference-board-directory>

工具保存全部单帧，并生成每组最多 8 帧、480×270 的可读 reels、全片概览、逐帧变化数据和逐组观察模板。制作与审片队员必须依次打开全部 reels，并在模板中按帧写出构图、主体、图形/颜色、文字、运动和不确定点；只有标题没有具体帧证据不算完成。领队必须先核验完整观察记录，再接受候选。概览图或少量抽样帧不算完整看片。若运行环境确实具备视频播放与视觉观察能力，还必须再按原速完整播放一次。没有播放能力时，报告必须明确说明动作判断来自连续帧组而非实时播放。

观察文件填完后先跑机械门槛，不靠领队目测篇幅：

    python Windows/tools/reference-board.py `
      --validate-observations <completed-observations.md> `
      --template <reference-board-directory>\observations-template.md `
      --validation-report <observation-gate.json>

命令逐组检查标题与顺序、六个字段、空模板占位，并要求每组至少引用一个本组帧号；缺任一项都会返回非零退出码。JSON 记录观察文件和模板的 SHA-256、每组引用帧及错误。领队只能在每人命令返回 0 后发 `GATE PASSED`。该检查证明证据结构完整，不能替代对内容的视觉判断。

素材目录同时包含多个镜头或角色的单件文件时，先运行统一素材对应工具：

    python Windows/tools/source-art-match.py `
      --reference <reference-video> `
      --art-directory <source-art-directory> `
      --output <match-report-directory> `
      --sample-count 12

工具用 SIFT 几何一致性给每个参考锚点列出候选素材，并生成全部素材缩略图及参考帧与局部对象的映射预览。透明素材条会被拆成多个局部对象，所以多人横排图可以逐人匹配，不会因为整体构型改变就完全丢失。报告仍是候选线索，不是完整的素材归属表：一个画面可能由多件素材合成，重复图形、平面色块和大幅变换都可能产生误匹配。制作队员必须查看预览并自行确认，再决定复用、裁剪、重绘或补图；不能因为排名第一就机械套用，也不能让领队把自己的逐镜头映射塞进独立试跑。

每个候选导出后运行统一对照工具：

    python Windows/tools/shot-fidelity.py `
      --reference <reference-video> `
      --candidate lead=<lead-video> `
      --candidate maker-a=<maker-a-video> `
      --output <review-directory>

工具输出逐帧指标、全片接触表、运动转场条带、最差帧和三联差异图。`technical_pass` 只说明尺寸、帧率和帧数相符，不能代替视觉验收。评审必须查看完整接触表、转场条带和正常速度播放；主体身份、剪影几何、动作节拍、文字位置或色板有明显偏差时不能签收。

工具还会给出 `motion-frame coverage`、被压掉的参考运动帧、最差静止段，以及按参考硬切分段的 `motion_beats`：每一段都会比较候选与参考的运动幅度比例和时序相关性。参考里有缓慢推近、候选却只做原地抖动时，即使每帧都在变化也会被 `motion_beat_flags` 拦下。默认要求是至少复现 65% 的参考运动帧、没有静止过量标记、且没有任何 motion-beat 标记；任一失败都不能进入视觉签收。

素材本身需要黑白、丝网印刷、海报化或有限色阶质感时，制作方先运行 `Windows/tools/art-finish-lab.py`，检查完整接触表后选择保留透明通道的处理版本。该工具只处理提供的源素材，不从参考视频取样。

## 镜头交接

1. 领队确定画布尺寸、帧率和每段的半开帧区间。每位队员把镜头从本地第 0 帧开始制作，并保存到各自的 .comp。多开编辑器时向所有实时调用传明确的 appPid。
2. 主工程使用 editor_shot 插入。它生成可移动、可展开的图层组，内部保留图层、关键帧、素材、抖动和拖尾等参数。替换传回源 .comp、同一个起点和原来的 replaceLayerId。相邻镜头和全片音轨留在主工程。
3. 审片按时间码反馈，优先看切点、停拍、部件连接和是否误把背景单独摇动。修订只替换该组，使用普通 Undo 可以恢复。

镜头和主工程须使用相同画布尺寸与帧率。Web Scene 请用 localFrame 或 localTime 计算镜头内运动。第一版按组交接，适合独立完成的镜头。跨镜头调整层和公用音轨由领队在主工程制作。工程格式沿用现有 .comp。

## 命令行试跑

本项目的团队启动脚本使用 OpenCode Go 订阅 API，模型默认是 DeepSeek V4.1 Flash。DSH 从自己的凭据存储解析 OPENCODE_GO_API_KEY，桌面端已经保存的同名凭据可直接复用。每次制作生成独立的 Go 路由会话 ID。模型路由仅作用于这次 headless 调用。

此启动脚本使用 DSH 0.2.2 系列自带的 Agent Teams。领队用小写名称通过 subagent 派发任务，成员通过共享任务板领取和完成。运行时和 DSH 配置单独放在本地 artifacts 目录，启动时只读取既有的凭据文件。App 和 MCP 从各自的构建目录运行。日志记录 DSH 版本、模型、退出码和墙钟时间。

    npm install --prefix Windows/artifacts/dsh-runtime-0.2.2-rc.5 --no-audit --no-fund --save-exact @deepseek-ai/dsh@0.2.2-rc.5

    pwsh -NoProfile -File Windows/tools/start-compositor-editors.ps1 -RunDirectory <local-output>

    pwsh -NoProfile -File Windows/tools/start-compositor-team.ps1 -Brief <brief.txt> -RunDirectory <local-output> -McpPath <Compositor.Mcp.exe>

编辑器启动器默认使用 `src/Compositor.App/bin/x64/Debug/net9.0-windows10.0.19041.0/Compositor.App.exe`，并校验它与当前 x64 Core 构建一致。不要从 `win-x64/` 子目录启动旧自包含输出：该目录可保留旧 DLL，导致源码已更新但运行中的 App 仍没有新能力。启动器会拒绝已存在的 Compositor 进程并写出 `editors.json` / `editor-launch.json`，供 brief 和证据归档使用。

若 DSH 模型可调用本机工具，队员可以直接保存各自的 .comp。文本模型也可以输出独立 Web Scene 源。对后一类输入，agent-team-compose.mjs 按计划导入各段、生成子工程、在主工程里拼接和导出，输出每个里程碑的时间。

    node Windows/tools/agent-team-compose.mjs <Compositor.Mcp.exe> <isolated-editor-PID> <plan.json>

计划包含 width、height、fps、frames、project、video 和 shots。每个 shot 提供 name、start、frames、source 和 project。所有项目路径可按计划文件位置解析。assets 将 HTML 中的 [[ASSET:label]] 映射到预先准备的本机 WebP，audio 可选择本地音轨。DSH 可以拆分画面和写动画。生图由单独工具提供，或采用现有原创素材、SVG 和 Canvas。需要核验视觉的队员按实际模型能力使用画面输入。

## 依赖

Agent Teams 与 MCP 客户端使用 [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness) 随附实现，见其 [MCP 配置文档](https://github.com/deepseek-ai/deepseek-harness/tree/master/packages/mcp/mcp-client)。
