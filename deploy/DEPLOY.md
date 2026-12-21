# TestPilot 测试环境部署

在 VS 中右键 TestPilot.Api 发布到**空文件夹**，选 Release、框架依赖、目标运行时“可移植”，关闭单文件和裁剪。复制整个文件夹，包括隐藏文件、`wwwroot/.vite`、`runtimes` 和 `tools/TestPilot.Export`。两种方式选择其一，避免多个实例同时管理同一工作区。

## 先配置数据库

核对发布目录的 `appsettings.json`，确保 `Database.Provider` 和 `Database.ConnectionString` 指向测试环境。VS 默认会复制源码配置，转交发布包前请移除开发库连接信息。

- MySQL 需先创建空库并填写测试库连接串。`AutoCreateTables=true` 创建缺失的表，旧表结构需要单独升级。
- 临时试用可设 `Provider` 为 `Sqlite` 并将 `ConnectionString` 清空。更换数据库不会自动迁移原数据。
- `DefaultEnvironmentBaseUrl` 填运行 TestPilot 的机器或容器能访问的被测服务地址。已有项目请在工作台修改执行环境。

只允许可信内网访问工作台。HTTP 会明文传输登录信息和 MCP 密钥。请限制防火墙来源，并限制配置文件、数据和备份的访问权限。

## Windows 服务

安装 ASP.NET Core Runtime 10。需要扫描源码时安装 .NET 10 SDK 和目标项目需要的 SDK。将文件放在固定的独立目录，例如 `D:\Apps\TestPilot`。确认 `ListenAddress` 和 `Port`，默认监听 `0.0.0.0:8001`。在该目录打开管理员 PowerShell，首次运行以下命令。

```powershell
.\Install-TestPilotService.ps1
Get-Service TestPilot
```

脚本以虚拟账号 `NT SERVICE\TestPilot` 注册并启动自动服务。程序目录授予读取和执行权限。专用状态目录 `%ProgramData%\TestPilot` 下的 `data` 和 `logs` 保存工作区文件和错误日志。已有部署请先停服并备份，把旧的 `data` 目录迁入该状态目录，保留原数据库。首次使用时，在服务器本机访问 `http://127.0.0.1:8001/` 创建账号。无桌面时可在受限的服务配置中设置 `TESTPILOT_ACCESS_PASSWORD`，使用 admin 登录。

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
