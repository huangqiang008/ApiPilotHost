-- TestPilot | MySQL 8.4 | 仅用于已选中的空库；不会删除或覆盖已有表。
-- v6 文件引用使用相对路径，单环境可变配置合计超过 4096 字节时外置加密。时间均由应用写入 UTC。
SET NAMES utf8mb4;

-- 01 项目
CREATE TABLE `av_project` (
  `project_id` BIGINT UNSIGNED NOT NULL AUTO_INCREMENT COMMENT '内部项目键，供各表关联',
  `project_uid` VARCHAR(128) NOT NULL COMMENT '对外项目ID，保留原字符串',
  `name` VARCHAR(255) NOT NULL COMMENT '项目名称',
  `source_path` VARCHAR(1024) NULL COMMENT '源码或项目文件路径',
  `pos` INT UNSIGNED NOT NULL DEFAULT 0 COMMENT '项目顺序',
  `catalog_initialized` TINYINT UNSIGNED NOT NULL DEFAULT 0 COMMENT '已初始化或主动清空',
  `schemas_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '当前模型集合',
  `scan_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '最近扫描差异',
  `design_revision` BIGINT UNSIGNED NOT NULL DEFAULT 1 COMMENT '计划、接口或生成记录变化时递增',
  `environment_revision` BIGINT UNSIGNED NOT NULL DEFAULT 1 COMMENT '环境或角色变更时递增',
  `created_at` DATETIME(6) NOT NULL COMMENT '创建时间',
  `updated_at` DATETIME(6) NOT NULL COMMENT '项目资料更新时间',
  `workspace_updated_at` DATETIME(6) NOT NULL COMMENT '工作区更新时间',
  PRIMARY KEY (`project_id`),
  UNIQUE KEY `uk_project_uid` (`project_uid`),
  KEY `ix_pos_project_id` (`pos`, `project_id`),
  CONSTRAINT `ck_project_1` CHECK (catalog_initialized IN (0,1))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='项目';

-- 02 工作台配置
CREATE TABLE `av_workspace` (
  `singleton_id` TINYINT UNSIGNED NOT NULL COMMENT '固定为1',
  `default_project_id` BIGINT UNSIGNED NULL COMMENT '默认项目，个人选择保存在会话',
  `mcp_enabled` TINYINT UNSIGNED NOT NULL DEFAULT 0 COMMENT 'MCP开关',
  `schema_version` INT UNSIGNED NOT NULL DEFAULT 6 COMMENT '表结构版本',
  PRIMARY KEY (`singleton_id`),
  KEY `ix_default_project_id` (`default_project_id`),
  CONSTRAINT `fk_workspace_default_project_id` FOREIGN KEY (`default_project_id`) REFERENCES `av_project` (`project_id`) ON DELETE SET NULL,
  CONSTRAINT `ck_workspace_1` CHECK (mcp_enabled IN (0,1)),
  CONSTRAINT `ck_workspace_2` CHECK (singleton_id = 1)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='工作台配置';

-- 03 附件目录
CREATE TABLE `av_attachment` (
  `attachment_id` BIGINT UNSIGNED NOT NULL AUTO_INCREMENT COMMENT '附件自增主键',
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `kind` VARCHAR(24) NOT NULL COMMENT '文件用途',
  `storage_key` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '相对存储键，包含项目目录和随机文件ID',
  `format_version` INT UNSIGNED NOT NULL DEFAULT 1 COMMENT '文件结构版本',
  `content_hash` CHAR(64) NOT NULL COMMENT '原始内容 SHA-256 十六进制文本',
  `dedup_hash` CHAR(64) NULL COMMENT '共享文件去重摘要，上传时包含扩展名，独占文件留空',
  `raw_bytes` BIGINT UNSIGNED NOT NULL COMMENT '原始字节数',
  `state` VARCHAR(16) NOT NULL COMMENT 'ready、missing或deleting',
  `created_at` DATETIME(6) NOT NULL COMMENT '首次提交时间',
  `gc_after` DATETIME(6) NULL COMMENT '允许检查回收的最早时间',
  PRIMARY KEY (`attachment_id`),
  UNIQUE KEY `uk_storage_key` (`project_id`, `storage_key`),
  UNIQUE KEY `uk_project_id_kind_dedup_hash` (`project_id`, `kind`, `dedup_hash`),
  KEY `ix_project_id_state_gc_after` (`project_id`, `state`, `gc_after`),
  CONSTRAINT `fk_attachment_project_id` FOREIGN KEY (`project_id`) REFERENCES `av_project` (`project_id`) ON DELETE RESTRICT,
  CONSTRAINT `ck_attachment_1` CHECK (state IN ('ready','missing','deleting')),
  CONSTRAINT `ck_attachment_2` CHECK (dedup_hash IS NULL OR kind = 'upload' OR dedup_hash = content_hash)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='附件目录';

-- 04 附件依赖
CREATE TABLE `av_attachment_dep` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `owner_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '计划文件相对路径',
  `child_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '冻结接口、模型或上传文件相对路径',
  PRIMARY KEY (`project_id`, `owner_file`, `child_file`),
  KEY `ix_project_id_child_file` (`project_id`, `child_file`),
  CONSTRAINT `fk_attachment_dep_project_id` FOREIGN KEY (`project_id`) REFERENCES `av_project` (`project_id`) ON DELETE RESTRICT,
  CONSTRAINT `fk_attachment_dep_owner_file` FOREIGN KEY (`project_id`, `owner_file`) REFERENCES `av_attachment` (`project_id`, `storage_key`) ON DELETE RESTRICT,
  CONSTRAINT `fk_attachment_dep_child_file` FOREIGN KEY (`project_id`, `child_file`) REFERENCES `av_attachment` (`project_id`, `storage_key`) ON DELETE RESTRICT,
  CONSTRAINT `ck_attachment_dep_1` CHECK (owner_file <> child_file)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='附件依赖';

-- 05 接口目录
CREATE TABLE `av_api` (
  `id` BIGINT UNSIGNED NOT NULL AUTO_INCREMENT COMMENT '接口自增主键',
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `api_id` VARCHAR(1024) NOT NULL COMMENT '完整接口标识',
  `method` VARCHAR(16) NOT NULL COMMENT '请求方法',
  `path` VARCHAR(1024) NOT NULL COMMENT '请求路径',
  `name` VARCHAR(255) NOT NULL COMMENT '列表展示名称',
  `group_name` VARCHAR(255) NOT NULL COMMENT '分组',
  `pos` INT UNSIGNED NOT NULL COMMENT '排序',
  `spec_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '完整接口定义及说明',
  `synced_at` DATETIME(6) NULL COMMENT '最近同步',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_av_api_project_id` (`project_id`, `id`),
  KEY `ix_project_id_group_name_pos` (`project_id`, `group_name`, `pos`),
  CONSTRAINT `fk_api_project_id` FOREIGN KEY (`project_id`) REFERENCES `av_project` (`project_id`) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='接口目录';

-- 06 执行环境
CREATE TABLE `av_environment` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `environment_id` VARCHAR(128) NOT NULL COMMENT '环境ID',
  `name` VARCHAR(255) NOT NULL COMMENT '环境名',
  `base_url` VARCHAR(1024) NOT NULL COMMENT '服务地址',
  `private_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '受保护环境配置的相对路径',
  `headers_json` TEXT NOT NULL COMMENT '请求头 JSON',
  `variables_json` TEXT NOT NULL COMMENT '环境变量 JSON',
  `pos` INT UNSIGNED NOT NULL COMMENT '环境顺序',
  PRIMARY KEY (`project_id`, `environment_id`),
  KEY `ix_project_id_pos` (`project_id`, `pos`),
  CONSTRAINT `fk_environment_project_id` FOREIGN KEY (`project_id`) REFERENCES `av_project` (`project_id`) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='执行环境';

-- 07 角色凭据
CREATE TABLE `av_role_credential` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `environment_id` VARCHAR(128) NOT NULL COMMENT '环境ID',
  `role_key` VARCHAR(80) NOT NULL COMMENT '规范化角色名',
  `role_name` VARCHAR(80) NOT NULL COMMENT '原始角色名',
  `header_name` VARCHAR(128) NOT NULL COMMENT '认证头名称',
  `prefix` VARCHAR(100) NOT NULL COMMENT '认证前缀，保留尾部空格',
  `token` TEXT NOT NULL COMMENT '角色令牌原文',
  `pos` INT UNSIGNED NOT NULL COMMENT '角色顺序',
  PRIMARY KEY (`project_id`, `environment_id`, `role_key`),
  CONSTRAINT `fk_role_credential_project_id` FOREIGN KEY (`project_id`) REFERENCES `av_project` (`project_id`) ON DELETE RESTRICT,
  CONSTRAINT `fk_role_credential_environment_id` FOREIGN KEY (`project_id`, `environment_id`) REFERENCES `av_environment` (`project_id`, `environment_id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='角色凭据';

-- 08 生成记录
CREATE TABLE `av_generation` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `generation_id` VARCHAR(128) NOT NULL COMMENT '生成ID',
  `mode` VARCHAR(32) NOT NULL COMMENT '生成方式',
  `title` VARCHAR(255) NOT NULL COMMENT '从目标提取的列表标题',
  `plan_count` INT UNSIGNED NOT NULL DEFAULT 0 COMMENT '当前关联计划数，随增删维护',
  `gap_count` INT UNSIGNED NOT NULL DEFAULT 0 COMMENT '未覆盖项数',
  `detail_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '目标、说明、来源和覆盖分析相对路径',
  `created_at` DATETIME(6) NOT NULL COMMENT '生成时间',
  `pos` INT UNSIGNED NOT NULL COMMENT '列表顺序',
  PRIMARY KEY (`project_id`, `generation_id`),
  KEY `ix_project_id_created_at_generation_id` (`project_id`, `created_at`, `generation_id`),
  KEY `ix_project_id_detail_file` (`project_id`, `detail_file`),
  CONSTRAINT `fk_generation_project_id` FOREIGN KEY (`project_id`) REFERENCES `av_project` (`project_id`) ON DELETE RESTRICT,
  CONSTRAINT `fk_generation_detail_file` FOREIGN KEY (`project_id`, `detail_file`) REFERENCES `av_attachment` (`project_id`, `storage_key`) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='生成记录';

-- 09 测试计划
CREATE TABLE `av_plan` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `plan_id` VARCHAR(128) NOT NULL COMMENT '计划ID',
  `name` VARCHAR(255) NOT NULL COMMENT '计划名称',
  `category` VARCHAR(60) NOT NULL COMMENT '业务分类',
  `environment_id` VARCHAR(128) NOT NULL COMMENT '环境逻辑引用',
  `generation_id` VARCHAR(128) NULL COMMENT '来源生成记录',
  `source` VARCHAR(32) NOT NULL COMMENT '来源类型',
  `pos` INT UNSIGNED NOT NULL COMMENT '列表顺序',
  `version` BIGINT UNSIGNED NOT NULL DEFAULT 1 COMMENT '计划版本，保存时比较并递增',
  `step_count` INT UNSIGNED NOT NULL COMMENT '步骤总数',
  `needs_review` TINYINT UNSIGNED NOT NULL DEFAULT 0 COMMENT '是否待复查',
  `plan_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '当前版本计划附件相对路径',
  `created_at` DATETIME(6) NOT NULL COMMENT '创建时间',
  `updated_at` DATETIME(6) NOT NULL COMMENT '最后修改时间',
  PRIMARY KEY (`project_id`, `plan_id`),
  KEY `ix_project_id_category_pos_plan_id` (`project_id`, `category`, `pos`, `plan_id`),
  KEY `ix_project_id_pos_plan_id` (`project_id`, `pos`, `plan_id`),
  KEY `ix_project_id_generation_id` (`project_id`, `generation_id`),
  KEY `ix_project_id_plan_file` (`project_id`, `plan_file`),
  CONSTRAINT `fk_plan_project_id` FOREIGN KEY (`project_id`) REFERENCES `av_project` (`project_id`) ON DELETE RESTRICT,
  CONSTRAINT `fk_plan_generation_id` FOREIGN KEY (`project_id`, `generation_id`) REFERENCES `av_generation` (`project_id`, `generation_id`) ON DELETE RESTRICT,
  CONSTRAINT `fk_plan_plan_file` FOREIGN KEY (`project_id`, `plan_file`) REFERENCES `av_attachment` (`project_id`, `storage_key`) ON DELETE RESTRICT,
  CONSTRAINT `ck_plan_1` CHECK (needs_review IN (0,1)),
  CONSTRAINT `ck_plan_2` CHECK (version > 0)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='测试计划';

-- 10 计划接口关联
CREATE TABLE `av_plan_api` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `plan_id` VARCHAR(128) NOT NULL COMMENT '计划ID',
  `api_row_id` BIGINT UNSIGNED NOT NULL COMMENT '同项目 av_api.id',
  PRIMARY KEY (`project_id`, `plan_id`, `api_row_id`),
  KEY `ix_project_id_api_row_id_plan_id` (`project_id`, `api_row_id`, `plan_id`),
  CONSTRAINT `fk_plan_api_project_id` FOREIGN KEY (`project_id`) REFERENCES `av_project` (`project_id`) ON DELETE RESTRICT,
  CONSTRAINT `fk_plan_api_api_row_id` FOREIGN KEY (`project_id`, `api_row_id`) REFERENCES `av_api` (`project_id`, `id`) ON DELETE CASCADE,
  CONSTRAINT `fk_plan_api_plan_id` FOREIGN KEY (`project_id`, `plan_id`) REFERENCES `av_plan` (`project_id`, `plan_id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='计划接口关联';

-- 11 执行任务
CREATE TABLE `av_execution` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `execution_id` VARCHAR(128) NOT NULL COMMENT '任务ID',
  `kind` VARCHAR(32) NOT NULL COMMENT 'plan 或 batch',
  `target_id` VARCHAR(128) NULL COMMENT '单计划任务的计划 ID',
  `name` VARCHAR(255) NOT NULL COMMENT '启动时名称',
  `status` VARCHAR(32) NOT NULL COMMENT '任务状态',
  `plan_version` BIGINT UNSIGNED NULL COMMENT '单计划启动版本',
  `pinned_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '单计划运行期间固定的计划文件相对路径',
  `run_id` VARCHAR(128) NULL COMMENT '单计划报告或批次当前展示的报告',
  `batch_id` VARCHAR(128) NULL COMMENT '批次运行标识',
  `owner_id` VARCHAR(128) NULL COMMENT '执行实例标识',
  `lease_until` DATETIME(6) NULL COMMENT '执行租约截至时间',
  `error_brief` VARCHAR(512) NULL COMMENT '脱敏错误摘要',
  `started_at` DATETIME(6) NOT NULL COMMENT '启动时间',
  `finished_at` DATETIME(6) NULL COMMENT '终止时间',
  PRIMARY KEY (`project_id`, `execution_id`),
  KEY `ix_project_id_started_at_execution_id` (`project_id`, `started_at`, `execution_id`),
  KEY `ix_status_lease_until` (`status`, `lease_until`),
  KEY `ix_project_id_target_id_status` (`project_id`, `target_id`, `status`),
  KEY `ix_project_id_run_id` (`project_id`, `run_id`),
  KEY `ix_project_id_pinned_file` (`project_id`, `pinned_file`),
  CONSTRAINT `ck_execution_target` CHECK (
    (`kind` = 'plan' AND `target_id` IS NOT NULL AND `plan_version` IS NOT NULL AND `batch_id` IS NULL)
    OR (`kind` = 'batch' AND `batch_id` IS NOT NULL AND `target_id` IS NULL AND `plan_version` IS NULL AND `pinned_file` IS NULL)
  ),
  CONSTRAINT `fk_execution_project_id` FOREIGN KEY (`project_id`) REFERENCES `av_project` (`project_id`) ON DELETE RESTRICT,
  CONSTRAINT `fk_execution_pinned_file` FOREIGN KEY (`project_id`, `pinned_file`) REFERENCES `av_attachment` (`project_id`, `storage_key`) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='执行任务';

-- 12 批次运行
CREATE TABLE `av_batch_run` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `batch_id` VARCHAR(128) NOT NULL COMMENT '本次运行ID',
  `execution_id` VARCHAR(128) NOT NULL COMMENT '关联任务 ID',
  `name` VARCHAR(255) NOT NULL COMMENT '启动时名称',
  `status` VARCHAR(32) NOT NULL COMMENT '批次状态',
  `started_at` DATETIME(6) NOT NULL COMMENT '批次开始',
  `finished_at` DATETIME(6) NULL COMMENT '批次结束',
  PRIMARY KEY (`project_id`, `batch_id`),
  KEY `ix_project_id_started_at_batch_id` (`project_id`, `started_at`, `batch_id`),
  UNIQUE KEY `uk_project_id_execution_id` (`project_id`, `execution_id`),
  CONSTRAINT `fk_batch_run_project_id` FOREIGN KEY (`project_id`) REFERENCES `av_project` (`project_id`) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='批次运行';

-- 13 批次条目
CREATE TABLE `av_batch_item` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `batch_id` VARCHAR(128) NOT NULL COMMENT '批次ID',
  `seq` INT UNSIGNED NOT NULL COMMENT '执行顺序，从0开始',
  `plan_id` VARCHAR(128) NOT NULL COMMENT '计划逻辑引用',
  `plan_version` BIGINT UNSIGNED NOT NULL COMMENT '启动时版本',
  `pinned_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '排队及执行期间固定的计划文件相对路径',
  `name` VARCHAR(255) NOT NULL COMMENT '当时计划名称',
  `status` VARCHAR(32) NOT NULL COMMENT '排队、执行或终态',
  `run_id` VARCHAR(128) NULL COMMENT '报告逻辑引用',
  `errors_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '预检错误列表相对路径',
  PRIMARY KEY (`project_id`, `batch_id`, `seq`),
  KEY `ix_project_id_plan_id_status` (`project_id`, `plan_id`, `status`),
  KEY `ix_project_id_run_id` (`project_id`, `run_id`),
  KEY `ix_project_id_pinned_file` (`project_id`, `pinned_file`),
  KEY `ix_project_id_errors_file` (`project_id`, `errors_file`),
  CONSTRAINT `fk_batch_item_project_id` FOREIGN KEY (`project_id`) REFERENCES `av_project` (`project_id`) ON DELETE RESTRICT,
  CONSTRAINT `fk_batch_item_batch_id` FOREIGN KEY (`project_id`, `batch_id`) REFERENCES `av_batch_run` (`project_id`, `batch_id`) ON DELETE CASCADE,
  CONSTRAINT `fk_batch_item_pinned_file` FOREIGN KEY (`project_id`, `pinned_file`) REFERENCES `av_attachment` (`project_id`, `storage_key`) ON DELETE RESTRICT,
  CONSTRAINT `fk_batch_item_errors_file` FOREIGN KEY (`project_id`, `errors_file`) REFERENCES `av_attachment` (`project_id`, `storage_key`) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='批次条目';

-- 14 报告摘要
CREATE TABLE `av_run` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `run_id` VARCHAR(128) NOT NULL COMMENT '报告ID',
  `plan_id` VARCHAR(128) NOT NULL COMMENT '执行时的计划ID',
  `plan_version` BIGINT UNSIGNED NOT NULL COMMENT '执行版本',
  `execution_id` VARCHAR(128) NULL COMMENT '任务逻辑引用',
  `plan_name` VARCHAR(255) NOT NULL COMMENT '执行时计划名',
  `plan_category` VARCHAR(60) NOT NULL COMMENT '执行时分类',
  `environment_id` VARCHAR(128) NOT NULL COMMENT '执行时环境ID',
  `environment_name` VARCHAR(255) NOT NULL COMMENT '执行时环境名称',
  `status` VARCHAR(32) NOT NULL COMMENT '业务结果',
  `started_at` DATETIME(6) NOT NULL COMMENT '开始时间，截到微秒',
  `start_ticks` BIGINT UNSIGNED NOT NULL COMMENT '开始时UTC时钟刻度，单位100纳秒',
  `finished_at` DATETIME(6) NULL COMMENT '结束时间',
  `elapsed_ms` BIGINT UNSIGNED NOT NULL COMMENT '耗时毫秒',
  `total_steps` INT UNSIGNED NOT NULL COMMENT '预计步骤数',
  `passed_steps` INT UNSIGNED NOT NULL COMMENT '通过数',
  `failed_steps` INT UNSIGNED NOT NULL COMMENT '失败数',
  `skipped_steps` INT UNSIGNED NOT NULL COMMENT '跳过数',
  `error_brief` VARCHAR(512) NULL COMMENT '首个错误摘要，已脱敏',
  `detail_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '本报告独占的详情相对路径',
  `detail_state` VARCHAR(16) NOT NULL COMMENT 'ready、partial、expired、failed或missing',
  `expires_at` DATETIME(6) NULL COMMENT '详情到期时间',
  PRIMARY KEY (`project_id`, `run_id`),
  KEY `ix_project_id_started_at_run_id` (`project_id`, `started_at`, `run_id`),
  KEY `ix_project_id_plan_id_start_ticks_run_id` (`project_id`, `plan_id`, `start_ticks`, `run_id`),
  KEY `ix_project_id_status_started_at_run_id` (`project_id`, `status`, `started_at`, `run_id`),
  KEY `ix_project_id_expires_at` (`project_id`, `expires_at`),
  UNIQUE KEY `uk_project_id_detail_file` (`project_id`, `detail_file`),
  CONSTRAINT `fk_run_project_id` FOREIGN KEY (`project_id`) REFERENCES `av_project` (`project_id`) ON DELETE RESTRICT,
  CONSTRAINT `fk_run_detail_file` FOREIGN KEY (`project_id`, `detail_file`) REFERENCES `av_attachment` (`project_id`, `storage_key`) ON DELETE RESTRICT,
  CONSTRAINT `ck_run_1` CHECK ((detail_state IN ('ready','partial') AND detail_file IS NOT NULL) OR (detail_state IN ('expired','failed','missing') AND detail_file IS NULL))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='报告摘要';

-- 15 最近执行结果
CREATE TABLE `av_latest_result` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `plan_id` VARCHAR(128) NOT NULL COMMENT '计划ID',
  `run_id` VARCHAR(128) NULL COMMENT '历史报告逻辑标识，可在裁剪后保留',
  `status` VARCHAR(32) NOT NULL COMMENT '最近终态',
  `started_at` DATETIME(6) NOT NULL COMMENT '开始时间',
  `start_ticks` BIGINT UNSIGNED NOT NULL COMMENT '与报告相同的开始刻度',
  `environment_id` VARCHAR(128) NOT NULL COMMENT '环境ID',
  `environment_name` VARCHAR(255) NOT NULL COMMENT '当时环境名',
  PRIMARY KEY (`project_id`, `plan_id`),
  KEY `ix_project_id_status_plan_id` (`project_id`, `status`, `plan_id`),
  CONSTRAINT `fk_latest_result_project_id` FOREIGN KEY (`project_id`) REFERENCES `av_project` (`project_id`) ON DELETE RESTRICT,
  CONSTRAINT `fk_latest_result_plan_id` FOREIGN KEY (`project_id`, `plan_id`) REFERENCES `av_plan` (`project_id`, `plan_id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='最近执行结果';

-- 16 执行范围与批次采集摘要
CREATE TABLE `av_execution_scope` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `scope_id` VARCHAR(160) NOT NULL COMMENT '运行、任务、检查点、最近完整结果、批次或批次条目标识',
  `scope_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '冻结的版本和选择范围、组状态或采集摘要',
  `coverage_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '批次原始报告与源码行详情的相对路径',
  `expires_at` DATETIME(6) NULL COMMENT '采集详情到期时间',
  PRIMARY KEY (`project_id`, `scope_id`),
  KEY `ix_scope_coverage_file` (`project_id`, `coverage_file`),
  CONSTRAINT `fk_scope_project_id` FOREIGN KEY (`project_id`) REFERENCES `av_project` (`project_id`) ON DELETE RESTRICT,
  CONSTRAINT `fk_scope_coverage_file` FOREIGN KEY (`project_id`, `coverage_file`) REFERENCES `av_attachment` (`project_id`, `storage_key`) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='执行范围与批次采集摘要';

-- 17 执行环境动态签名
CREATE TABLE `av_request_signing` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `environment_id` VARCHAR(128) NOT NULL COMMENT '环境ID',
  `path_prefix` VARCHAR(1024) NOT NULL COMMENT '签名路径前缀',
  `secret` TEXT NOT NULL COMMENT '签名密钥',
  PRIMARY KEY (`project_id`, `environment_id`),
  CONSTRAINT `fk_signing_environment` FOREIGN KEY (`project_id`, `environment_id`) REFERENCES `av_environment` (`project_id`, `environment_id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='执行环境动态签名';

-- 18 执行环境公共认证与自动登录
CREATE TABLE `av_environment_auth` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `environment_id` VARCHAR(128) NOT NULL COMMENT '环境ID',
  `auth_json` TEXT NOT NULL COMMENT '公共认证开关、免认证接口、登录规则及各身份登录参数，不含运行时令牌',
  PRIMARY KEY (`project_id`, `environment_id`),
  CONSTRAINT `fk_auth_environment` FOREIGN KEY (`project_id`, `environment_id`) REFERENCES `av_environment` (`project_id`, `environment_id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='执行环境认证配置';

-- 19 执行环境动态请求头脚本
CREATE TABLE `av_signing_script` (
  `project_id` BIGINT UNSIGNED NOT NULL COMMENT '所属项目',
  `environment_id` VARCHAR(128) NOT NULL COMMENT '环境ID',
  `script_json` TEXT NOT NULL COMMENT '脚本源码、请求头名称和排除路径后缀',
  PRIMARY KEY (`project_id`, `environment_id`),
  CONSTRAINT `fk_script_signing` FOREIGN KEY (`project_id`, `environment_id`) REFERENCES `av_request_signing` (`project_id`, `environment_id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='执行环境动态请求头脚本';

-- 20 共享配置版本。绑定记录保存在计划中，历史版本独立保留。
CREATE TABLE `av_profile` (
  `project_id` BIGINT UNSIGNED NOT NULL,
  `environment_id` VARCHAR(128) NOT NULL,
  `profile_id` VARCHAR(64) NOT NULL,
  `version` INT NOT NULL,
  `name` VARCHAR(80) NOT NULL,
  `created_at` DATETIME(6) NOT NULL,
  `profile_file` VARCHAR(384) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  PRIMARY KEY (`project_id`, `environment_id`, `profile_id`, `version`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin ROW_FORMAT=DYNAMIC COMMENT='共享配置版本';
