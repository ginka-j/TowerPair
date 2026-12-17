# 编译玩家版

玩家使用 Releases 的完整压缩包即可。下面的步骤用于开发和核对代码。

## 依赖

使用 Windows、.NET 9 SDK、自己安装的《杀戮尖塔 2》v0.115.0 或 v0.114.0、由该版本生成的仅编译用 publicized `sts2.dll`。游戏运行时仍使用原厂程序集。请勿上传游戏程序集。

需要生成编译引用时，可用 [SpireNet](https://github.com/YuuLuo/spirenet) 的 host/tools/Publicizer。在本地编译这个工具。将对应游戏目录内的原厂 sts2.dll 作为输入，另选一个全新目录输出编译引用。使用工具的 --expect-sha256 参数指定下表中的原厂摘要。只在本机操作，切勿把编译引用覆盖进游戏。

在 TowerPair 源码根目录的 PowerShell 中执行以下命令，替换两个本机路径。

```powershell
.\tools\build_player.ps1 -Game '游戏根目录' -Api '本机的编译引用\sts2.dll'
```

默认构建完整版，输出在 `PlayerMod/bin/Full/net9.0`。仅旧版游戏 v0.114.0 可加 `-Lite` 构建纯规则版，输出在 `PlayerMod/bin/Release/net9.0`。脚本只编译，不会启动和改动游戏。

如果系统禁用了 PowerShell 脚本，可在源码根目录用以下等价的 .NET 命令构建完整版。先核对游戏版本及两个文件的 SHA-256。编译脚本会检查同一行的两个摘要。

| 游戏 | 原厂 sts2.dll | Publicizer 编译引用 |
|---|---|---|
| v0.115.0 | `395dc11003ea6abed934d9ce13cec62c151715b30399a0d7805978a4e3bdbbf0` | `9a9bed52ed0030be4ef374e300aa1bf0acb1def3597e5d5045916c24032d5a9a` |
| v0.114.0 | `ddceb87905b6096deb7be975922e24a53992453675df26df545b1c46b1826c5d` | `684fb1222ef5d81527a1d3693c85f37dfb34a4f653f58b9b88897cccfdc9b7e2` |

```powershell
dotnet build .\PlayerMod\PlayerMod.csproj -c Release -p:WithNetwork=true "-p:Runtime=游戏根目录\data_sts2_windows_x86_64" "-p:Api=本机的编译引用\sts2.dll"
```

## 组装测试包

完整版的 34 个权重文件请从 [当前版本的玩家包](https://github.com/ginka-j/TowerPair/releases/download/v0.4.3/TowerPair-0.4.3-Full.zip) 解压到本地。完整包把 `TowerPair.dll`、`TowerPair.json` 和对应版本的 `Weights` 放在同一目录。下列打包脚本需要 Python 3.11 或更新版本。运行 MOD 无需 Python。

```powershell
python tools/package_player.py --full --weights '解压后的完整版\TowerPair\Weights'
```

轻量版构建后可执行 `python tools/package_player.py`。脚本检查文件列表、版本、模型摘要、二进制依赖与压缩包内容。打包输出在 `发布`，不应提交到 Git 历史。

## 兼容范围

完整版在启动时核对游戏版本及主程序集标识。Local/GameApi.cs 会在启用补丁前绑定对应的伤害预览、旋律和指挥棒接口。模型仍用训练时的 v0.114.0 词表。接口适配不代表新版本胜率相同。测试时可以用 TQ_FULLRUN=yes 和 TQ_GOAL=99 在隔离副本记录整局结束，结果以该次游戏历史为准。

## 代码结构

- `TowerPair/Local` 负责菜单、单屏房间、建议、出牌与接管。真人联机仅允许本机角色提交操作。
- `TowerPair/Sdk` 保留了所选 SpireNet 组件及其许可。游戏线程把双方状态编码为一份观察快照，后台只处理快照和模型数据。
- `PlayerMod/Inference` 负责观测分表、动作历史、张量运算和选取合法动作。生成的 C# 前向方法随 DLL 一起编译，游戏过程中不会加载另一份代码。按座位共 36 个入口、34 份独立的模型数据。每次对局只加载本局用到的模型。
- `PlayerMod/Inference/Compiled/PolicyData.g.cs` 固定组合、模型文件名与 SHA-256。权重用未加密 TPW1 数字格式，按小端存储。开头为四字节魔数和 32 位张量个数。每个张量按一个字节的数据类型、一个字节的维数、每维 32 位长度以及连续数值排列。较大的浮点权重使用半精度储存，加载后转换成单精度。个别非常接近的分数可能改变排序。
- `tools/portable` 是开发期的导出工具。只有重新训练和导出模型才需要本地检查点、匹配的 SpireNet 部分模块及 CPU 版 PyTorch。它们依赖本地开发缓存，构建已发布 DLL 时不用运行。
- `qa` 是独立测试项目。请勿安装在正常游戏目录。离线数值对照工具是 `qa/PortableProbe`，输入为开发者用隔离游戏记录制作的本地样本。角色名、输入张量、原始观察数据、上一步实际动作与参考分数逐个比对。测试存档、录像、运行日志均未随源码分发。

## 发布检查

可先在仓库根目录运行 `node qa/preview.test.cjs` 测试界面预览。此项不依赖游戏进程或模型。实测范围见 [TESTING.md](../TESTING.md)。

测试程序集仅在无图形界面、禁用 Steam 的隔离副本中运行。用 TQ_VERSION=yes 检查内置版本兼容性，用 TQ_PEER=first/second/three/four 分别检查两个座位及三、四人房。TQ_UISEED=yes 测试本地种子输入，TQ_LAYOUT=yes 检查多怪时提示行的实际可见范围。开发用的 LeftCheck 不放进发布包。双进程测试时，两份隔离游戏副本分别用 1 和 2 作为本地测试 ID，两端只在各自测试档中启用 LeftCheck，按用例另装 TowerPair。TQ_RELAY 分别设置为 host、client，TQ_RELAYID 设为相同的 16 位十六进制测试编号，事先在 .run/checks 下新建同编号的 transport_ 目录。使用测试传输层，原始消息仅在本机隔离目录传递。版本、内容校验、游戏出牌同步均走游戏原有流程。

复测首页新开与续局、选角添加队友、暂停和交还操作、出牌与选牌、事件、商城、宝箱及模拟真人座位。每次游戏更新后重新验证游戏版本、程序集、UI 节点和存档兼容性。使用本地回放通过不代表真实 Steam 朋友联机或创意工坊审核已经通过。
