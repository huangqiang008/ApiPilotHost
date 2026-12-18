# 历史回归材料

这里保留旧版原生 JS 页面、旧接口与已撤下场景的测试代码，供迁移对照。发布包只使用 TestPilot.Web 的 Vue 构建产物。
tests/plan-sidebar.cjs 和 tests/run-sidebar.cjs 通过 load-workbench.cjs 读取旧页面。
AiContract 仅链接 TestPilotBackups.cs 和 TestPilotLegacyPlanContext.cs 做兼容性断言。当前页面以 tests/simple-workbench.cjs 回归为准。
