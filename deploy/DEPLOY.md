# TestPilot 测试环境部署

在 VS 中右键 TestPilot.Api 发布到**空文件夹**，选 Release、框架依赖、目标运行时“可移植”，关闭单文件和裁剪。复制整个文件夹，包括隐藏文件、`wwwroot/.vite`、`runtimes` 和 `tools/TestPilot.Export`。两种方式选择其一，避免多个实例同时管理同一工作区。

## 先配置数据库

核对发布目录的 `appsettings.json`，确保 `Database.Provider` 和 `Database.ConnectionString` 指向测试环境。VS 默认会复制源码配置，转交发布包前请移除开发库连接信息。

- MySQL 需先创建空库并填写测试库连接串。`AutoCreateTables=true` 创建缺失的表，旧表结构需要单独升级。
- 临时试用可设 `Provider` 为 `Sqlite` 并将 `ConnectionString` 清空。更换数据库不会自动迁移原数据。
- `DefaultEnvironmentBaseUrl` 填运行 TestPilot 的机器或容器能访问的被测服务地址。已有项目请在工作台修改执行环境。

**迁移已有库时，请同时迁移对应的 `data/objects`。** 数据库登记附件的相对路径和校验值，计划正文、接口快照、上传文件和报告详情保存在磁盘。普通发布包不含这些业务文件。停服后一起备份数据库和附件，再将附件按原目录结构复制到目标数据目录。不要让两个使用不同附件目录的实例同时写同一个库。

若日志显示缺少 `data/objects/…`，先核对当前连接的库和实际数据路径。Windows 安装脚本把服务的 `TESTPILOT_DATA_DIR` 设为程序所在目录，附件保存在 `<发布目录>\data\objects`。自定义该变量时应填写 `data` 的上级目录。请从同一份备份补齐缺失文件，保留已有文件，再启动服务。仅创建空目录无法恢复计划。

只允许可信内网访问工作台。HTTP 会明文传输登录信息和 MCP 密钥。请限制防火墙来源，并限制配置文件、数据和备份的访问权限。

## Windows 服务

仅部署到 Windows 时，VS 也可选择 `win-x64` 自包含发布，安装脚本会直接使用 `TestPilot.Api.exe`。框架依赖发布需要安装 ASP.NET Core Runtime 10。需要扫描源码时两种方式都要安装 .NET 10 SDK 和目标项目需要的 SDK。

将完整发布目录放到固定位置，例如 `D:\Apps\TestPilot`。确认 `ListenAddress` 和 `Port`，默认监听 `0.0.0.0:8001`。**首次安装双击 `Install-TestPilotService.cmd` 并确认管理员提示**。安装后在 `services.msc` 按 F5 查看 TestPilot。也可在该目录打开管理员 PowerShell 执行以下命令。

```powershell
.\Install-TestPilotService.ps1
Get-Service TestPilot
```

如果服务已经注册但启动失败，在发布目录双击 `Check-TestPilotService.cmd`。它会显示服务状态、系统事件编号和最近应用日志的错误类别。使用 MySQL 时，它还会读取随包配置、对应环境的配置文件及机器或服务级的 `Database__ConnectionString`，测试配置的单个 TCP 地址，等待最多 5 秒。检查从当前登录账号执行，不发送数据库凭据，不修改服务或数据。若出现连接拒绝或超时，先核对测试库地址、端口、监听范围和访问规则。若连接成功，仍需确认库名、账号授权和 TLS。修正配置后执行 `Start-Service TestPilot`，无需重新注册。

运行 `.\Install-TestPilotService.cmd -WhatIf` 可预检文件与启动命令，不注册服务。安装失败时请保留窗口中的错误信息。脚本运行中捕获的错误会显示阶段和日志路径（安装账号的 `%TEMP%\TestPilot-Install-*.log`）。如果 PowerShell 策略阻止了脚本运行，请将窗口中的策略提示交给服务器管理员处理。若显示已注册但启动失败，请检查发布目录下的 `logs`、Windows 事件查看器、数据库连接和端口，修复后执行 `Start-Service TestPilot`。

脚本以虚拟账号 `NT SERVICE\TestPilot` 注册并启动自动服务。程序目录授予读取和执行权限，仅对发布目录下的 `data` 和 `logs` 授予修改权限。更新时保留这两个目录。首次使用时，在服务器本机访问 `http://127.0.0.1:8001/` 创建账号。无桌面时可在受限的服务配置中设置 `TESTPILOT_ACCESS_PASSWORD`，使用 admin 登录。

**旧版 Windows 服务切换目录**。仅替换程序不会更新已注册服务的环境变量。先用 `Check-TestPilotService.cmd` 查看服务数据路径，确认新旧目录对应同一工作区，备份数据库及两处数据。将新版脚本放在已注册服务的程序目录，双击 `Use-TestPilotLocalData.cmd` 并确认管理员提示。脚本会暂停正在运行的服务，从 `%ProgramData%\TestPilot\data` 向程序目录的 `data` 补齐缺失文件，保留原件及历史日志。遇到同名不同内容的文件时停止切换，请先核对两份文件。切换后恢复原运行状态，原本已停止的服务需手动启动。自定义目录和其他服务账号不会自动迁移。

更新时先 `Stop-Service TestPilot`，备份数据库、状态目录和配置，替换原路径下的程序文件，恢复测试环境配置，再 `Start-Service TestPilot`。无需重新注册。移除服务时先停服，再执行 `sc.exe delete TestPilot`，数据单独保留。

## Linux 容器

在安装了 Docker Engine 和 Docker Compose 的 Linux 主机上，进入发布目录。复制 `.env.example` 为 `.env`，填写宿主机的实际内网 IPv4 地址 `TESTPILOT_HOST_IP` 和 admin 密码 `TESTPILOT_ACCESS_PASSWORD`。按需修改 `TESTPILOT_PORT`，默认 8001。密码包含 $ 或 # 时使用单引号包裹。保护此文件并避免提交。

```sh
docker compose config --quiet
docker compose up -d --build
docker compose ps
docker compose logs --tail 80 testpilot
```

用 `http://宿主机内网IP:映射端口/` 登录。Compose 将这个地址配置为 `PublishedUrl`，供 Host 校验和 MCP 地址生成。容器内固定监听 8001。容器中的 localhost 指向容器自身。宿主机上的数据库和业务服务请填写容器能访问的内网地址。

`appsettings.json` 只读挂载，确保容器用户 app 可以读取。命名卷 `testpilot-state` 挂载到 `/state`，保留工作区文件和日志。升级前备份数据库和卷，保留 `.env` 与测试库配置，然后执行 `docker compose up -d --build --force-recreate`。停止用 `docker compose down`，勿加 `-v`，避免删除数据。

## 源码扫描

无需单独启动 TestPilot.Export。只扫描信任的源码，构建会运行项目自定义步骤。Windows 服务账号需要读取源码、写入 bin 和 obj、访问包缓存，并预先以同一身份还原依赖。容器镜像包含 .NET 10 SDK。扫描时可在 Compose 的 volumes 中另加一行 `- /srv/testpilot-source:/source`，为容器用户提供可写的专用源码副本，在容器中执行 `docker compose exec testpilot dotnet restore /source/YourProject.csproj`，工作台选择容器内路径。仅支持 Windows 构建的项目建议在 Windows 服务上扫描。
