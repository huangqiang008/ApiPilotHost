type ToolGuide = {
  name: string
  title: string
  example: string
  more?: { title: string; example: string }[]
}

export const tools: ToolGuide[] = [
  {
    name: 'testpilot_list_projects',
    title: '查找已录入的项目',
    example: '按名称和源码路径查找项目，列出各项目的接口和计划数量。',
  },
  {
    name: 'testpilot_scan_apis',
    title: '预览并应用接口变更',
    example:
      '用 action=preview 和 source_mode=client 读取本地源码，提交完整 OpenAPI 并列出新增、变更和移除的接口。等我确认后再用 action=apply 提交这次预览。',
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
      '用 action=context 获取字段清单。源码在本地时逐个阅读并用相对文件路径:行号作为 evidence，再用 action=save 提交有依据的字段说明。',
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
      '用 preview_only=true 预览计划。更新时保留已有数据组和人工预期。等我确认后用 preview_revision 提交，告诉我保存了哪些计划，先不执行。',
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
      '只校验已选计划。指定组时传 data_row_ids，省略会校验全部启用组。列出缺少的参数、文件、角色和待确认项，展示项目、环境、地址和数据组。不要执行。',
  },
  {
    name: 'testpilot_execute_plan',
    title: '执行一条计划 · 真实请求',
    example:
      '我确认仅执行刚才核对的计划和数据组一次。先用 testpilot_validate_plan 复检，未就绪或项目、计划、环境、地址、组或版本变化就停止。使用复检结果和相同的 data_row_ids 启动，告诉我执行进度。',
  },
  {
    name: 'testpilot_execution',
    title: '查进度、看报告与回归分析',
    example:
      '用 action=get 查询刚才的任务。结束后按组汇总通过、失败、跳过的步骤，列出失败断言的预期和实际值，不重跑。',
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
    title: '把本地源码交给智能体',
    hint: '源码留在智能体所在电脑。智能体本地读取并生成完整 OpenAPI，TestPilot 服务器只保存接口、计划和测试数据。',
    prompt:
      '请在本地读取项目源码，使用 source_mode=client 预览接口变更。服务器只接收完整 OpenAPI，不读取本地路径。先给我看预览，暂不导入。',
  },
  {
    title: '看过预览后，导入接口',
    hint: '会一起导入预览中扫描成功的项目。如果只需要其中一个，回到上一步，改用它的项目文件重新扫描。',
    prompt:
      '请导入刚才预览中的所有成功项目，按源码补齐请求参数和返回字段的说明。告诉我导入了哪些项目、各有多少个接口，还有哪些字段缺少依据。',
  },
  {
    title: '在工作台查看接口，按需配置测试环境',
    hint: '刷新页面，在顶部选中刚导入的项目，打开「API 接口」查看结果。只录入接口，到这里就完成了。要跑测试，在「项目设置 → 执行环境」填写服务地址，按需填写公共或角色 token，点击「保存环境」。',
  },
  {
    title: '告诉智能体你想测什么',
    hint: '把订单示例换成你的业务目标。有需求文档或测试用例可以一起发。导入了多个项目时，写明要测的项目名称。',
    prompt:
      '请为刚导入的项目设计“创建订单后查询”的集成测试，检查查到的商品和数量是否与下单时一致。结合源码和已有用例，列出测试步骤、预期结果、需要我提供的数据，以及会写入或清理哪些数据。只预览，不保存、不执行。',
  },
  {
    title: '保存计划，补齐测试数据',
    hint: '步骤和预期符合需求后再发送。缺少参数或文件时，在「AI 计划 → 集中准备输入」补齐并保存，再请智能体重新检查。',
    prompt:
      '请保存刚才预览的计划，内容有变化就停下。检查每组数据和预期结果，列出还缺的输入、测试环境、服务地址和会改动的数据。先不要执行。',
  },
  {
    title: '检查无误后，运行一次测试',
    hint: '这一步会发送真实请求，可能创建订单。先看清测试地址和要跑的数据组。需要批量执行或采集覆盖率时，改用「常用任务」中的批量执行，避免重复运行。',
    prompt:
      '请在刚才核对的测试环境中，只运行刚才检查过的计划和数据组一次。执行前再次校验，如果未就绪，或项目、计划、环境、地址、数据组、版本有变化，就停止并告诉我原因。',
  },
  {
    title: '查看测试结果',
    hint: '在「执行记录」查看每一步的请求和响应，或让智能体直接总结。',
    prompt:
      '请跟进刚才的测试直到结束，按数据组总结通过、失败和跳过的步骤。失败时对照预期和实际结果说明原因，再列出还没有验证的业务场景。不要重跑。',
  },
]

export const followUpSteps = [
  {
    title: '更新已有项目的接口',
    hint: '代码有变化时，先看哪些接口和计划会受影响。',
    prompt: '请在本地读取这个项目绑定的源码，用 source_mode=client 预览接口变更，列出新增、变更、移除的接口和需要复查的测试计划。先预览，暂不更新。',
  },
  {
    title: '批量执行与覆盖率采集',
    hint: '在「AI 计划 → 批量执行」选择计划和数据组。已配置采集目标时可勾选「采集代码覆盖率」。在网页执行完再发送下面的指令。',
    prompt:
      '请从执行记录找到刚才的批次，汇总测试结果、代码行和分支覆盖情况。如果有多个可能的批次，先让我按时间选择。未采集或数据不完整时说明原因，不启动新任务。',
  },
  {
    title: '按未命中分支补测',
    hint: '适用于已采集完整覆盖率的批次。补测后可在批次报告里查看新增覆盖的代码。',
    prompt:
      '请对照源码，找出这次测试没有走到的分支，说明触发条件。相同流程在原计划追加数据组，流程不同再新建计划，保留已有预期。只预览补测方案，不保存、不执行。',
  },
  {
    title: '对比历史并诊断失败',
    hint: '指定同一计划的两次执行时间，或让智能体列出记录供你选择。',
    prompt:
      '请列出最近的执行记录，让我选两次结果进行对比。对新增的失败说明预期、实际结果、可能原因和排查建议。等我确认后再保存诊断，不重跑。',
  },
  {
    title: '核对测试数据和清理状态',
    hint: '在「总览 → 测试数据管理」查看资源和准备模板。',
    prompt:
      '请检查本次测试使用的数据，区分新建、复用和来源不明的数据，列出哪些已清理、哪些还需处理。不要删除任何数据。',
  },
  {
    title: '代码变更后筛选回归计划',
    hint: '在「总览 → 变更影响」也可以选择指定提交或版本范围。',
    prompt:
      '请分析 Git 工作区的改动，列出受影响的接口，建议重跑哪些计划并说明原因。标出还没覆盖的改动和执行前需要解决的问题，先不执行。',
  },
]
