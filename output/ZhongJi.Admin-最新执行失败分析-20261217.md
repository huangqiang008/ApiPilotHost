ZhongJi.Admin 最新执行失败分析（2026-12-17）

分析范围：2026-12-17 12:13:08–12:13:27（Asia/Shanghai）的批量执行，共 65 条计划。环境为“中机管理端（本机 33000）”，请求目标为 http://localhost:33000。

执行 ID：`execution_4aa2360d41414229bc9586960d1644fe`。
项目 ID：`project_8146a8a798724c6a955c301a6513893f`。

41 条计划通过，24 条计划失败。317 个步骤中，171 个通过、24 个失败、122 个因前置失败跳过；实际发送的 195 个步骤请求均返回 HTTP 200。失败由业务返回值或断言判定触发，没有记录到连接失败、超时或 HTTP 5xx。

本轮失败触发点可分为：9 条工作台断言行为变化，以及 15 条测试数据或前置条件不满足。当前证据没有确认中机业务接口的新缺陷；被跳过的追加、编辑、删除、鉴权等步骤仍未验证。

| 原因 | 数量 | 计划 | 已确认的证据 |
|---|---:|---|---|
| JSON 路径缺失的断言行为变化 | 9 | P05、P06、P07、P08、P10、P11、P12、P18、P19 | 返回的数据实际为 2 行；旧计划用 `$.data.data[2] equals null` 验证没有第 3 行，新引擎直接报“响应缺少路径”。P06 同时受 `$.data.header[1]` 影响。 |
| 计划假定整个材料库目录为空 | 6 | C04–C09 | 第一步断言 `$.data == []`，实际有 30 个根节点，包含高温合金、钛合金等业务目录。 |
| 复用的 Excel 图号已经入库 | 5 | I08、I09、I10、I12、I13 | 解析已返回 `duplicate.recordCode`，并指向 12 月 15 日的记录；计划仍以 `Action=create` 提交，返回 `-10135`“产品图号已存在”。 |
| 固定账号已存在 | 2 | U03、U04 | 第一步期望查询总数为 0，实际为 1；记录创建于 12 月 15 日且已停用，停用不会删除账号。 |
| 固定改名目标发生重名 | 1 | P01 | 期望 `AV_P01_152ca28acc30`，实际 `AV_P01_152ca28acc30(1)`；同一目标名在 12 月 15 日的通过记录中已被使用。 |
| 固定失败任务已转换成功 | 1 | S09 | 固定文件 ID=39，期望状态 5，实际状态 2。12 月 15 日同一计划曾通过，状态依次为 5→0，当前已有提取文本。 |

**9 条数组断言失败的变更依据**

12 月 15 日 P05、P06 的历史报告中，响应同样只有 2 行数据、1 个表头；不存在的下标被当成 null，相关断言通过。今天 10:08:58 提交 `f161ce4` 后，代码明确区分 JSON null 与路径不存在：

- 提交前 `Core/ApiVerifyRunner.cs:849–868` 的 `ReadJsonPath` 对下标越界返回 null，随后 `equals null` 可以通过。
- 当前 [ApiVerifyVariables.cs](F:/AI/ApiPilotHost/Core/Execution/ApiVerifyVariables.cs:39) 的 `TryReadJsonPath` 对缺字段或越界返回 false。
- 当前 [ApiVerifyAssertions.cs](F:/AI/ApiPilotHost/Core/Execution/ApiVerifyAssertions.cs:30) 将 false 转为“响应缺少路径”错误。

因此这是已有计划与新断言语义不兼容，不能把这 9 条失败直接归因于产品导入、更新或鉴权失败。P18/P19 在带认证的正常基线读取时就停止，全部无 token/无效 token 请求均被跳过。

**其余失败的源码与历史依据**

- 用户：[UserOper.cs](E:/GitLab/PartLib/ZhongJiS5/serverapi/ZhongJi.Admin/Components/UserOper.cs:42) 查询包含停用账号；[DisableUser](E:/GitLab/PartLib/ZhongJiS5/serverapi/ZhongJi.Admin/Components/UserOper.cs:179) 只更新状态。U03/U04 使用保存好的固定账号名，成功停用后重跑仍会查到旧账号。
- 类目：C04–C09 除了要求全库为空，后续还按根节点固定位置提取新类目，因此只去掉第一步空库断言还不足以恢复正确性，需要按本轮测试节点识别数据。
- 检测导入：[InspectionImportOper.cs](E:/GitLab/PartLib/ZhongJiS5/serverapi/ZhongJi.Admin/Components/InspectionImportOper.cs:49) 对已存在图号的 create 明确返回 -10135；“无法提取 rid”是未创建成功后的连带错误，不是另一个独立根因。解析中的 IMAGE_EMPTY 是警告，`canConfirm=true`，不是本轮阻断原因。
- 产品改名：[ProductOper.cs](E:/GitLab/PartLib/ZhongJiS5/serverapi/ZhongJi.Admin/Components/ProductOper.cs:157) 会查询已有名称并调用 GenerateUniqueName，持久化最终名称。P01 的结果符合当前防重名实现。
- 标准文件：[RetryTaskInfo](E:/GitLab/PartLib/ZhongJiS5/serverapi/ZhongJi.Admin/Components/StandardFileOper.cs:382) 只允许状态 5 的文件重试并置为 0；[PdfExtractJob.cs](E:/GitLab/PartLib/ZhongJiS5/serverapi/ZhongJi.Admin/Jobs/PdfExtractJob.cs:86) 将转换成功记为 2。S09 本轮在检查失败状态时就停止，没有调用重试接口。

**建议处理顺序**

1. 先处理断言语义与旧计划的兼容性。显式 null 与路径不存在应分别表达；给数组数量或路径不存在提供明确校验方式，再更新这 9 条计划。当前引擎尚不支持数组 length/notExists，不能直接把它们当作现成功能写入计划，也不应只删除数量约束。
2. 让测试数据可重复运行：账号、产品改名目标和检测图号使用每次运行独立的值；检测图号需在实际提交的 Excel 样本中变化，仅修改提取变量不会改变后端重新解析的图号。确需清理时只针对本轮新建且已识别的测试记录。
3. C04–C09 改为在现有目录内创建专用测试节点，按节点编码/名称定位并验证本轮变化；保留原有业务目录，去掉依赖全库为空和固定下标的设计。
4. S09 应提供本轮专用的失败任务，或明确将“当前存在失败样本”列为执行前提；不可持续依赖已成功转换的 ID=39。
5. 修正后先核对计划、文件、变量和执行目标，再针对受影响计划执行验证。本次分析未修改计划、业务数据或代码，也未发起新的业务请求。

**逐条失败索引**

| 计划 | 首个失败步骤 | 跳过步骤数 | 原因 | 运行报告 ID |
|---|---|---:|---|---|
| U03 创建普通用户、更新姓名并停用 | 确认测试账号未被占用 | 6 | 账号已存在 | `run_4c8bd5aed7d6474f957db5c96ea93ffc` |
| U04 重复创建账号保持原用户唯一 | 确认测试账号未被占用 | 6 | 账号已存在 | `run_eeabb8b2eee4424aa866a98d3c175bf3` |
| C04 类目新建、改名、删除与回读 | 确认材料库目录为空 | 6 | 全库为空的假设不成立 | `run_41a334e0df5d4692a0424ece9fb625bb` |
| C05 重复创建同名类目不增加节点 | 确认材料库目录为空 | 6 | 全库为空的假设不成立 | `run_db5ae74443a941318dcba1144048091c` |
| C06 非空父类目删除被拒绝 | 确认材料库目录为空 | 9 | 全库为空的假设不成立 | `run_50a77e7d36c847dd931b80778279ff29` |
| C07 子类目移动到根目录 | 确认材料库目录为空 | 9 | 全库为空的假设不成立 | `run_0214321823194f59b9814c220c9e554a` |
| C08 同级类目排序持久化 | 确认材料库目录为空 | 9 | 全库为空的假设不成立 | `run_9995219359c449e187e64576ed3321c0` |
| C09 禁止将父目录移到自身子目录 | 确认材料库目录为空 | 9 | 全库为空的假设不成立 | `run_cd454a2c3112438492a895970003dde2` |
| S09 失败的转换任务重新入队 | 核对失败状态 | 2 | 失败样本已变为成功状态 | `run_1c1ec0537a5b4ab38c83eb6704b78790` |
| I08 创建后再次解析识别重复图号 | 按创建模式保存新图号 | 4 | 图号已存在 | `run_a222a8b7282f469a89d3d3d1a67418e1` |
| I09 同一图号重新导入保留编码 | 按创建模式保存新图号 | 3 | 图号已存在 | `run_6ff22cca207447588d7baa683e606661` |
| I10 错误的覆盖目标被拒绝且原记录不变 | 按创建模式保存新图号 | 3 | 图号已存在 | `run_5dc1da4137b54738bc04d3b2ea5937dd` |
| I12 编辑检测产品名称并保留性能数组 | 按创建模式保存新图号 | 3 | 图号已存在 | `run_18e5dd187de741afbd29fc9311bada52` |
| I13 旧版图片编辑请求不会覆盖本轮记录 | 按创建模式保存新图号 | 3 | 图号已存在 | `run_ab22f15008d544d19187a6d3c9ac302a` |
| P01 创建、读取和改名持久化 | 读取改名结果 | 2 | 目标名称已存在 | `run_33d3214a7789439ea8d7b679f45b1ec7` |
| P05 同表头重复追加保留历史行 | 记录两行基线 | 3 | 断言语义变化 | `run_0229f9257fc8410a9de6bdc6145ff9d7` |
| P06 不同表头追加合并 | 确认基线表头和两行 | 3 | 断言语义变化 | `run_de959433e53043e4913e5a3b9ccaaf1f` |
| P07 再次覆盖导入替换原行 | 记录覆盖前两行编码 | 4 | 断言语义变化 | `run_9ee7e082739d4d6381aff672a8802404` |
| P08 批量编辑实际更新并保留未提交行 | 记录动态属性对象以避免手填键 | 3 | 断言语义变化 | `run_85790bf0ad4a4caaabfee6486e357566` |
| P10 批量编辑中的未知属性拒绝且零部分写入 | 记录批次修改前的完整状态 | 3 | 断言语义变化 | `run_0498010b736143ce912a5dc7150efb10` |
| P11 未知数据行编辑不会新增记录 | 提取真实属性对象 | 2 | 断言语义变化 | `run_119ea93b479d4641a0fd1de69c5cf7ed` |
| P12 删除单条数据并重复删除 | 保存待删除行和保留行 | 4 | 断言语义变化 | `run_e4ca4b1ee3ea43e2a82900a6e3d92847` |
| P18 无 token 拒绝全部产品接口 | 记录权限拒绝前的完整详情 | 10 | 断言语义变化 | `run_5d5006e066de4df7b6f5732decc875fb` |
| P19 无效 token 拒绝全部产品接口 | 记录权限拒绝前的完整详情 | 10 | 断言语义变化 | `run_e575080c5515417286f3c50338d442a2` |

数据来源：[执行记录](F:/AI/ApiPilotHost/data/ZhongJi.Admin/reports/executions.json)、[逐步报告](F:/AI/ApiPilotHost/data/ZhongJi.Admin/reports/runs.json)、[保存的计划](F:/AI/ApiPilotHost/data/ZhongJi.Admin/plans.json)，并通过 MCP apiverify_execution 核对了最新任务状态与项目归属。报告不包含登录凭据。
