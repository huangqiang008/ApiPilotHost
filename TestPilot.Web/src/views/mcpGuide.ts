type ToolGuide = {
  name: string
  title: string
  example: string
  more?: { title: string; example: string }[]
}

export const tools: ToolGuide[] = [
  {
    name: 'testpilot_list_projects',
    title: '核对项目 ID',
    example: '列出项目名称、源码路径和 ID，核对目标项目。后续操作沿用同一个项目 ID。',
  },
  {
    name: 'testpilot_scan_apis',
    title: '预览并应用接口变更',
    example:
      '用 action=preview 扫描已绑定的源码，列出新增、变更和移除的接口。保留预览 ID，等我确认后再用 action=apply 提交。',
  },
  {
    name: 'testpilot_get_apis',
    title: '查找接口和响应定义',
    example:
      '搜索“订单”，按 api_id 读取创建、查询和导出接口的详情，列出必填参数、各状态码的响应结构和下载格式。',
  },
  {
    name: 'testpilot_complete_descriptions',
    title: '根据源码补充接口说明',
    example:
      '用 action=context 展开响应结构，逐个接口阅读源码。用 action=save 只补有依据的字段说明，汇总实际新增数和待确认项。',
  },
  {
    name: 'testpilot_get_plan_context',
    title: '读取计划和设计依据',
    example:
      '列出测试环境和订单相关计划。按 plan_id 读取已有步骤、数据组和断言，按 generation_id 追溯来源、功能测试点和缺口。',
    more: [
      {
        title: '按目标或已有用例设计',
        example:
          '根据“创建订单后查询”选择环境和接口，带上 include_source=true。有用例用 testCases 模式保留编号和预期，否则用 selfTest 模式结合需求和源码设计集成测试。列出依据和缺口，先不保存。',
      },
    ],
  },
  {
    name: 'testpilot_save_plans',
    title: '预览并保存计划',
    example:
      '用上下文的项目 ID 和 revision，先以 preview_only=true 预览拟保存的计划。更新时保留原 ID、已有数据组和人工预期。等我确认后用 preview_revision 提交，返回计划 ID，先不执行。',
    more: [
      {
        title: '多组数据与功能测试点',
        example:
          '同一流程用 dataRowsVersion=1 和 dataRows 表达不同商品和数量，保留公共断言，按组追加差异预期。用 generation.points 和计划 checks 关联来源、数据组、步骤与断言。仅预览，不执行。',
      },
      {
        title: '自动准备与复用模板',
        example:
          '先查同环境的 setupTemplates，适用时用 useSetupFrom 引用来源计划。允许复用时用 lookup 查找，唯一匹配才复用，空数组才新建，多条则阻断。需隔离的写入用新数据，声明 resource 策略，禁止清理已有数据。仅预览。',
      },
      {
        title: '响应结构与下载内容',
        example:
          '有 JSON 响应定义时启用 validateResponse，保留业务断言。下载用 attachment 按依据核对 CSV、XLSX 的表头、行数和关键值，或 ZIP 的文件名、数量和摘要。缺少预期时标为待确认，仅预览。',
      },
      {
        title: '业务状态流转',
        example:
          '按需求分别设计允许和拒绝取消订单的计划。同一订单依次查询、操作、再查询，用 transition 检查前后状态。拒绝时还须断言明确的失败结果和状态未变。仅预览。',
      },
      {
        title: '审查后只追加断言',
        example:
          '根据已核实的审查项，传 plans=[] 和 append_assertions，逐项注明步骤、适用组和依据。先用 preview_only=true 展示新增检查，等我确认后用 preview_revision 提交，不执行。',
      },
    ],
  },
  {
    name: 'testpilot_validate_plan',
    title: '校验计划和数据组',
    example:
      '只校验已选计划。指定组时传 data_row_ids，省略会校验全部启用组。列出缺少的参数、文件、角色和待确认项，返回项目、环境、地址、组 ID 和执行版本。不要执行。',
  },
  {
    name: 'testpilot_execute_plan',
    title: '执行一条计划 · 真实请求',
    example:
      '我确认仅执行刚才核对的计划和数据组一次。先用 testpilot_validate_plan 复检，未就绪或项目、计划、环境、地址、组或版本变化就停止。用复检的 project_id、revision 和相同的 data_row_ids 启动，返回任务 ID。',
  },
  {
    name: 'testpilot_execution',
    title: '查进度、看报告与回归分析',
    example:
      '用 action=get 和 execution_id 查询任务。结束后按组汇总通过、失败、跳过的步骤，列出失败断言的预期和实际值。已知历史运行 ID 时用 run_id 查报告，不重跑。',
    more: [
      {
        title: '历史记录与版本对比',
        example:
          '用 action=history 列出历史，让我选定基线和目标。用 action=compare 传 baseline_id 和目标 run_id 或 batch_id，对比同一计划的两次运行或两个已结束批次，列出新增失败、恢复和响应差异。',
      },
      {
        title: '失败诊断与保存结论',
        example:
          '用 action=diagnose 和 run_id 逐页读取失败证据，区分环境、数据、断言和服务问题。列出依据和建议，等我确认后再用 action=record_diagnosis 带原 revision 和 diagnosis 保存结论，不重跑。',
      },
      {
        title: '有效性审查',
        example:
          '用 action=audit 和 plan_id 分页审查每个启用组。结合需求、源码和同版本报告核实弱断言、重复检查、写入后未复查和附件缺少内容验证等提示。区分误报和待补检查，先不改计划。',
      },
      {
        title: '功能测试点与证据',
        example:
          '用 action=quality 和 generation_id 查看本轮功能测试点，追溯到数据组、步骤、断言和报告。区分已验证、失败、缺少证据及尚未覆盖的需求。',
      },
      {
        title: '覆盖率与补测线索',
        example:
          '用 action=get 和 batch_id 核对批次的采集状态。已采集时用 action=gaps 分页查未命中的源码行和分支，结合源码说明触发条件、所需数据和不可达原因。先不改计划。',
      },
      {
        title: 'Git 变更影响',
        example:
          '用 action=impact 和 mode=worktree 分析工作区变更。列出候选接口、受影响计划、推荐理由、预检阻塞和无法判断的范围。先不执行。',
      },
      {
        title: '测试资源与清理范围',
        example:
          '用 action=resources 查看准备步骤和保留报告中的资源。按计划和数据组列出新建资源、保留策略及清理状态。只列建议，不删除数据。',
      },
      {
        title: '停止指定任务',
        example:
          '仅对刚才明确指定的运行中任务用 action=stop 和 execution_id 请求停止，再查最终状态和已写入的数据。不要重跑或清理，停止不会回滚已有写入。',
      },
    ],
  },
]

export const projectSteps = [
  {
    title: '核对项目并预览接口变更',
    hint: '先选中项目，在「项目设置」绑定服务端可访问的源码，配置测试地址和角色凭据。已有最新接口时可跳到第 3 步。',
    prompt:
      '用 testpilot_list_projects 核对项目 ID，用 testpilot_get_plan_context 核对测试环境。用 testpilot_scan_apis 预览源码变更，列出新增、变更和移除的接口，保留预览 ID，等我确认。',
  },
  {
    title: '应用预览并补充接口说明',
    hint: '确认扫描范围后再发送。完成后刷新「API 接口」查看字段和响应结构。',
    prompt:
      '我确认应用刚才的接口预览。用 testpilot_scan_apis 提交该预览 ID，用 testpilot_get_apis 找到创建和查询订单的接口，再用 testpilot_complete_descriptions 按源码补齐缺失说明。列出接口 ID 和仍不明确的字段。',
  },
  {
    title: '设计集成测试并预览数据组',
    hint: '有需求或用例时一并提供。先看每个测试点检查什么、数据从哪里来、会写入什么。',
    prompt:
      '用 testpilot_get_plan_context 结合需求、用例和源码设计“创建订单后查询”。提取订单 ID，回查商品和数量。相同流程按输入分组，关联功能测试点和断言。检查可复用的准备模板，需要隔离时用新数据。列明写入和清理策略，缺少的依据或输入留待确认。用 testpilot_save_plans 仅预览，不保存、不执行。',
  },
  {
    title: '确认保存并审查测试有效性',
    hint: '确认计划预览后发送。刷新「总览 → 测试有效性审查」查看提示，在「AI 计划 → 计划详情 → 智能体任务」可进一步检查附件、响应和状态流转。',
    prompt:
      '我确认保存刚才预览的计划。用 testpilot_save_plans 带 preview_revision 原样提交，版本变化就停下。返回计划 ID 和生成记录 ID。用 testpilot_execution 的 audit 结合需求和源码复核每组断言。需要追加检查时仅预览 append_assertions，等我确认，不执行。',
  },
  {
    title: '补齐输入并选定执行范围',
    hint: '先处理审查建议，在「AI 计划 → 集中准备输入」填参数、选文件并保存。指定要跑的数据组，省略组 ID 会选中全部启用组。',
    prompt:
      '用 testpilot_validate_plan 校验“创建订单后查询”。列出所选组 ID、缺少的参数、角色、文件和待确认项。展示项目、计划、环境、服务地址、写入及清理影响，保留本次执行版本。等我确认，不执行。',
  },
  {
    title: '确认执行所选计划',
    hint: '会发送真实请求，可能创建订单。需要批量执行或采集覆盖率时，改用下方「批量执行与覆盖率采集」，跳过本步，避免重复写入。',
    prompt:
      '我确认在刚才核对的环境执行“创建订单后查询”一次。用 testpilot_validate_plan 复检，未就绪或目标、数据组、版本变化就停止。否则用相同的 data_row_ids 和复检返回的项目 ID、执行版本调用 testpilot_execute_plan，返回任务 ID。',
  },
  {
    title: '查报告并核对功能测试点',
    hint: '在「执行记录」查看步骤或导出 HTML，在「总览 → 功能测试点」核对证据。停止任务不会回滚已写入的数据。',
    prompt:
      '用 testpilot_execution 的 get 按任务 ID 查询到结束，逐组列出结果和运行 ID。核对订单 ID、商品和数量，列出失败预期与实际值。再用 quality 按生成记录 ID 核对测试点，列出缺失证据和未覆盖的需求。不要重跑。',
  },
]

export const followUpSteps = [
  {
    title: '批量执行与覆盖率采集',
    hint: '在「AI 计划 → 批量执行」选计划和组。已配置采集目标时可选「采集代码覆盖率」。确认后在网页执行，结束后提供批次 ID 再发送下方指令。',
    prompt:
      '用 testpilot_execution 的 history 核对指定批次，用 get 传 batch_id 查看结果。核对构建、环境和采集状态，分别汇总执行结果、行和分支覆盖情况。未采集或数据不完整时说明限制，不启动新任务。',
  },
  {
    title: '按未命中分支补测',
    hint: '需要有完整采集明细的批次。确认补测预览后再保存，重新预检并在网页采集，在「批次报告 · 测试覆盖度」比较新增命中。',
    prompt:
      '用 testpilot_execution 的 gaps 分页读取该批次未命中的行和分支，对照源码排除重复项并标明不可达原因。用 testpilot_save_plans 带 supplement_batch_id 和 preview_only=true 预览。原计划只追加数据组和映射，流程改变另建计划。保留人工预期，等我确认，不执行。',
  },
  {
    title: '对比历史并诊断失败',
    hint: '从「执行记录」选择同一计划的两次运行，指定基线与目标。只有确认保存诊断时才会写入结论。',
    prompt:
      '用 testpilot_execution 的 history 核实运行 ID，用 compare 对比基线和目标。对新增失败用 diagnose 读取证据，说明预期、实际值、可能原因和排查建议。等我确认再用 record_diagnosis 和诊断版本保存，不重跑。',
  },
  {
    title: '核对测试数据和清理状态',
    hint: '在「总览 → 测试数据管理」查看资源和准备模板。需要手动清理时，逐项核对来源和绑定的清理步骤后在网页确认。',
    prompt:
      '用 testpilot_execution 的 resources 核对本次报告中的资源和清理状态。结合步骤结果区分新建、复用和无法确认来源的数据，列出待处理项。不要删除任何数据。',
  },
  {
    title: '代码变更后筛选回归计划',
    hint: '在「总览 → 变更影响」可选择工作区、指定提交或版本范围。核对推荐依据后进入批量预检，接口有变更时先重新扫描并复查计划。',
    prompt:
      '用 testpilot_execution 的 impact 分析 Git 工作区变更，列出受影响的接口、候选计划、缺口和无法判断的范围。核对计划是否待复查，给出推荐回归范围和预检阻塞项，先不执行。',
  },
]
