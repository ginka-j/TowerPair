# 构建 TowerPair 0.5.1

玩家可直接使用 [Steam 创意工坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3857801451) 或 [Releases](https://github.com/ginka-j/TowerPair/releases/latest) 的完整版。以下步骤供开发者复现构建。

## 准备本地依赖

使用 Windows、.NET 9 SDK，以及自己安装的游戏 v0.111.1 和 v0.115.0 两份独立副本。两份都留在仓库外。用 [SpireNet](https://github.com/YuuLuo/spirenet) 的 `host/tools/Publicizer` 在本机生成仅供编译的两份 `sts2.dll` 引用。输入为各版本 `data_sts2_windows_x86_64` 内的原厂文件，`--expect-sha256` 填对应的原厂摘要。每份引用用单独的空文件夹存放。切勿替换或上传游戏程序集。

| 构建输入 | 原厂 sts2.dll 的 SHA-256 | 编译引用的 SHA-256 |
|---|---|---|
| v0.111.1 | `3fb1fa1bf0249087b706a5d0f062a60579e2f5b08df4ee477ddd6f2607f654d5` | `c6b690111c74fc1e347a37e06fe47c2cf39532a56ff4b539d76dbe6acdcf728f` |
| v0.115.0 | `395dc11003ea6abed934d9ce13cec62c151715b30399a0d7805978a4e3bdbbf0` | `9a9bed52ed0030be4ef374e300aa1bf0acb1def3597e5d5045916c24032d5a9a` |

## 在仓库根目录执行

```powershell
$inputs = @{
  Game       = '本机测试版游戏目录'
  Api        = '测试版编译引用目录\sts2.dll'
  PublicGame = '本机正式版游戏目录'
  PublicApi  = '正式版编译引用目录\sts2.dll'
}
.\tools\build_player.ps1 @inputs
```

可用 `-Dotnet` 指定本机 `dotnet.exe`。构建脚本校验四份文件，根据锁文件还原 `Mono.Cecil 0.11.6`，编译 `tools/CompatRef`。该工具为编译器补充少量旧接口签名，生成 `.cache/compat/sts2.compile-only.dll`。所有编译引用只留在开发目录。玩家包不含游戏程序集、构建工具和测试插件。游戏运行时使用原厂文件，模组通过一个 `TowerPair.dll` 适配不同版本。

完整版输出至 `PlayerMod/bin/Universal`。v0.114.0 使用同一个成品，在该版本的隔离副本中另测。旧项目的 `-Lite` 仅用于维护 v0.114.0 的规则版，不能替代 0.5.1 完整版。

## 打包

用 Python 3.11 或更高版本打包。34 份权重来自 [0.5.1 完整包](https://github.com/ginka-j/TowerPair/releases/download/v0.5.1/TowerPair-0.5.1-Full.zip)。运行游戏无须 Python。

```powershell
python tools/package_player.py --full --weights '解压后的完整版\TowerPair\Weights'
python tools/make_repository.py
```

打包脚本校验权重、文件清单和压缩包内容，输出在 `发布`。仅源码清单中的文件进入仓库。开发缓存、权重和游戏引用不提交到 Git。

## 兼容范围

入口按版本和主程序集标识匹配。`TowerPair/Local/GameApi.cs` 处理旧版和新版的联机大厅、商店、伤害预览及选牌接口。双人模型保留训练时的 v0.114.0 词表。三、四人试用时，房主用自己与下一位队友的组合，AI 队友各用自己与房主的组合。输入会包含其他座位。真人联机仅推理安装者的座位。

## 代码结构

- `TowerPair/Local` 负责菜单、单屏房间、建议、出牌与接管。真人联机仅允许本机角色提交操作。
- `TowerPair/Sdk` 保留了所选 SpireNet 组件及其许可。游戏线程把全队状态编码为一份观察快照，后台只处理快照和模型数据。
- `PlayerMod/Inference` 负责观测分表、动作历史、张量运算和选取合法动作。生成的 C# 前向方法随 DLL 一起编译，游戏过程中不会加载另一份代码。按座位共 36 个入口、34 份独立的模型数据。每次对局只加载需要的模型。同一份权重可复用，观测、历史动作和推理状态按座位隔离。
- `PlayerMod/Inference/Compiled/PolicyData.g.cs` 固定组合、模型文件名与 SHA-256。权重用未加密 TPW1 数字格式，按小端存储。开头为四字节魔数和 32 位张量个数。每个张量按一个字节的数据类型、一个字节的维数、每维 32 位长度以及连续数值排列。较大的浮点权重使用半精度储存，加载后转换成单精度。个别非常接近的分数可能改变排序。
- `tools/portable` 是开发期的导出工具。只有重新训练和导出模型才需要本地检查点、匹配的 SpireNet 部分模块及 CPU 版 PyTorch。它们依赖本地开发缓存，构建已发布 DLL 时不用运行。
- `qa` 是独立测试项目。请勿安装在正常游戏目录。离线数值对照工具是 `qa/PortableProbe`，输入为开发者用隔离游戏记录制作的本地样本。角色名、输入张量、原始观察数据、上一步实际动作与参考分数逐个比对。测试存档、录像、运行日志均未随源码分发。

## 测试

运行 `node qa/preview.test.cjs` 检查静态预览。`qa/LeftCheck.csproj` 单独针对测试游戏的原版编译引用构建，传入对应的 `-p:Runtime=...` 和 `-p:Api=...`，正式版另传 `-p:GameBranch=111`。LeftCheck 只用于独立无图像、禁用 Steam 的 QA 副本，不得安装在正常游戏目录中。

每个用例都用独立的 `.run/checks/<用例名>` 以及分开的 APPDATA、LOCALAPPDATA 和临时目录，游戏用户目录指向该用例的 `AppData/PairSandbox`。使用 `--headless --force-steam=off --audio-driver Dummy`，测试入口要求 `TQ_RUN=isolated` 和沙箱路径。日志保存为 `trace.log`。用 `python qa/audit.py 用例名` 复查座位、投票、自动接管和商店退出。

| 环境变量 | 用途 |
|---|---|
| `TQ_HOME=yes`、`TQ_SIZE=4`、`TQ_RESIZE=yes` | 由主菜单进组队，反复增减座位并核对准备状态 |
| `TQ_STARTONLY=yes`、`TQ_UISEED=yes` | 验证选角、种子和准备状态后退出，不开始一局 |
| `TQ_LOAD=yes`、`TQ_KEEPDECK=yes` | 在手动商店续局用例中核对房主牌组和金币 |
| `TQ_AUTO=yes`、`TQ_SWAP=yes`、`TQ_LAYOUT=yes` | 分别用于托管、接手与多怪提示布局 |
| `TQ_FULLRUN=yes`、`TQ_GOAL=99` | 跑到一局结束，不能由单局推算胜率 |
| `TQ_LONGFOE=yes` | 在首个敌方回合临时减速约 19 秒。检查日志中出现 slow enemy start 和 slow enemy complete，出牌阶段恢复后仍由 1P 连续托管 |
| `TQ_VERSION=yes` | 验证游戏原有的版本和模组检查 |
| `TQ_PEER=first/second/three/four`、`TQ_PEERBATTLE=yes` | 模拟真人座位，检查其他玩家手牌、能量和投票 |

联机测试在本机开 2 至 4 个隔离进程。各端都加载测试驱动，按用例选择哪几端装 TowerPair。每个进程的测试档案和日志都放进各自的目录。

- 全部进程使用相同的游戏版本、`TQ_SIZE`（2、3 或 4）与 `TQ_RELAYID`（全新 16 位十六进制编号）。先建立空目录 `.run/checks/transport_<编号>`。
- 从 1 开始为每个座位分配不同的 `TQ_CLIENTID`，并让游戏参数 `--clientId` 使用相同编号。1P 设 `TQ_RELAY=host`，其余进程用 `TQ_RELAY=client`。
- 测试传输层只在本机传递游戏消息，握手、版本检查、投票和出牌走原游戏流程。详见 [TESTING.md](../TESTING.md)。
