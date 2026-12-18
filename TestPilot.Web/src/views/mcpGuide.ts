export const tools = [
  {
    name: 'testpilot_list_projects',
    title: '查找项目 ID',
    example: '列出项目名称、源码路径和项目 ID，核对目标项目后，后续调用使用同一个 project_id。',
  },
  {
    name: 'testpilot_scan_apis',
    title: '扫描并录入接口',
    example: '扫描当前项目绑定的源码，列出接口变更。先给我看预览，等我确认后再应用。',
  },
  {
    name: 'testpilot_get_apis',
    title: '查找接口详情',
    example: '搜索“订单”相关接口，列出请求方法和路径，再展示创建订单的必填参数和响应结构。',
  },
  {
    name: 'testpilot_complete_descriptions',
    title: '补充接口说明',
    example: '找出缺少说明的字段，逐个接口阅读源码，只保存有依据的说明，汇总实际新增数和待确认项。',
  },
  {
    name: 'testpilot_get_plan_context',
    title: '读取计划和设计依据',
    example:
      '列出当前项目的测试环境和订单相关计划。如果已有“创建订单后查询”计划，请展示步骤、断言和设计依据。',
  },
  {
    name: 'testpilot_save_plans',
    title: '新建或更新计划',
    example: '用刚读取的项目 ID 和版本保存我们讨论好的计划。修改已有计划时保留原 ID，返回计划 ID，先不执行。',
  },
  {
    name: 'testpilot_validate_plan',
    title: '检查计划能否执行',
    example: '校验刚保存的计划，列出缺少的参数、文件或角色，并告诉我目标环境和服务地址。先不执行。',
  },
  {
    name: 'testpilot_execute_plan',
    title: '执行一条计划',
    example: '我确认执行刚才校验的这条计划。请先重新校验，目标和版本一致且已就绪时才启动一次，返回任务 ID。',
  },
  {
    name: 'testpilot_execution',
    title: '查进度、看报告或停止任务',
    example: '用刚才的任务 ID 查询进度，完成后列出失败步骤、预期和实际结果。不要重跑。',
  },
]

export const projectSteps = [
  {
    title: '预览接口变更',
    hint: '先新建或选中项目。在「项目设置」中绑定服务端可访问的源码目录或 Web 项目文件，保存测试环境的服务地址和角色凭据。',
    prompt:
      '先用 testpilot_list_projects 核对项目 ID，再用 testpilot_get_plan_context 核对测试环境，再用 testpilot_scan_apis 预览源码中的接口变更。列出新增、变更和移除的接口，保留预览 ID，等我确认。',
  },
  {
    title: '录入接口并补充说明',
    hint: '核对预览范围后再发送。录入后刷新工作台，在「API 接口」查看接口和字段。',
    prompt:
      '我确认应用刚才的预览。请用 testpilot_scan_apis 提交该预览 ID，用 testpilot_get_apis 找到创建和查询订单的接口，再用 testpilot_complete_descriptions 根据源码补齐并保存缺失的说明。列出接口 ID 和仍不明确的字段。',
  },
  {
    title: '生成并保存测试计划',
    hint: '有需求文档或测试用例时，把文件位置一起发给智能体。保存后刷新「AI 计划」，检查步骤和预期结果。',
    prompt:
      '用 testpilot_get_plan_context 读取测试环境和上述接口的相关源码。请设计“创建订单后查询”集成测试，从创建响应中提取订单 ID，按 ID 查询并核对商品和数量。注明依据，缺少的输入留待填写，用 testpilot_save_plans 保存并返回计划 ID，先不执行。',
  },
  {
    title: '补齐输入并校验',
    hint: '在「AI 计划 → 集中准备输入」填写参数，按需选择文件并保存。校验提示缺项时，补齐后重复这一步。',
    prompt:
      '请用 testpilot_validate_plan 校验刚保存的计划，列出待补项、项目、计划、环境、服务地址和可能写入的数据，保留本次校验版本，等我确认后再执行。',
  },
  {
    title: '确认并执行测试',
    hint: '这条指令会向目标服务发送真实请求，可能创建订单。确认测试环境和数据无误后再发送。',
    prompt:
      '我确认在刚才核对的测试环境执行“创建订单后查询”一次。先用 testpilot_validate_plan 重新校验，若未就绪或目标、版本有变化就停下。否则用校验返回的项目 ID 和版本调用 testpilot_execute_plan，返回任务 ID。',
  },
  {
    title: '查看结果并分析失败原因',
    hint: '刷新「执行记录」，打开对应记录即可查看步骤详情或导出 HTML 报告。若要中止任务，可让智能体按任务 ID 停止，已写入的数据不会自动回滚。',
    prompt:
      '用 testpilot_execution 按刚才的任务 ID 查询进度，直到任务结束。根据最终报告列出通过、失败和跳过的步骤，重点核对订单 ID、商品和数量。说明失败断言的预期值、实际值和排查建议，不要重跑。',
  },
]
