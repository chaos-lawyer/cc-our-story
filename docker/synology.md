# 在群晖上安装 CC Our Story

适用于可运行 Container Manager 的 x86-64 或 ARM64 群晖。安装 Synology Photos，确认两人可以分别登录自己的个人空间。整个过程无需挂载照片目录或开启共享空间。

## 1. 准备项目

从 [版本发布页](https://github.com/chaos-lawyer/cc-our-story/releases) 下载以 `-synology.zip` 结尾的文件，解压到独立目录，例如 `/volume1/docker/cc-our-story`。包内的 `docker-compose.yml` 已指定该版本镜像。首次安装时复制 `env.example` 为 `.env`。

编辑 `.env`，去掉 DSM 地址前面的注释符号并替换为实际地址。例如使用以下设置。

```dotenv
OURSTORY_SYNOLOGY_URL=https://nas.example.com:5001
OURSTORY_PHOTO_CACHE_MB=64
HTTP_BIND=127.0.0.1
HTTP_PORT=8080
```

- 填写容器能访问、证书受信任且域名匹配的 **DSM 根地址**。不要添加 Photos 路径、分享链接、账号或密码。建议让容器将该域名解析到 NAS 的内网地址。
- 日记站点使用另一个域名，例如 `story.example.com`。保留回环监听，通过同一台 NAS 的 HTTPS 反向代理访问。若 8080 已占用，可更改 `HTTP_PORT`，并同步调整下文的目标端口。
- 和风天气默认关闭。启用前请校准 NAS 时间，在「后台 → 站点设置 → 天气服务」填写 API Host、开发者 ID、项目 ID、凭据 ID 和 Ed25519 私钥，保存后测试连接。也可通过环境变量和只读文件部署。原彩云凭证无法复用，详见[和风天气 JWT 配置与迁移](https://github.com/chaos-lawyer/cc-our-story/blob/main/docker/weather.md)。

## 2. 启动并保存初始口令

在 [Container Manager → 项目 → 新增](https://kb.synology.com/en-global/DSM/help/ContainerManager/docker_project) 中，项目名填 `cc-our-story`，选择上述目录和其中的 `docker-compose.yml`，启动项目。无需另建 Web Station 门户。也可在 NAS 上以有 Docker 权限的账号进入项目目录执行以下命令。两种方式任选其一。

```sh
docker compose config --quiet
docker compose pull
docker compose up -d
docker compose ps
docker compose logs web
```

若镜像为私有，拉取前用 `docker login ghcr.io -u 你的GitHub登录名` 登录，按提示输入具备 `read:packages` 权限的 [GitHub 经典个人访问令牌](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-container-registry)。不要把令牌写入 YAML 或站点配置。

**首次启动请立即在容器日志里分别保存 `boy` 和 `girl` 的随机口令。** 重建容器后旧日志可能丢失。

如果忘记登录名，在项目目录运行 `docker compose exec web dotnet OurStory.Web.dll --list-accounts` 查看两个账号的当前登录名。只有忘记口令时才需要运行 `docker compose exec web dotnet OurStory.Web.dll --reset-password '当前登录名'`，请用查到的登录名替换引号中的内容。

## 3. 通过 HTTPS 访问站点

在 DSM 的 [控制面板 → 登录门户 → 高级 → 反向代理](https://kb.synology.com/en-me/DSM/help/DSM/AdminCenter/system_login_portal_advanced) 新建规则，给站点域名配置有效证书。

| 设置 | 示例 |
| --- | --- |
| 来源 | HTTPS，`story.example.com`，443 |
| 目标 | HTTP，`127.0.0.1`，8080 |
| 请求头 | 覆盖 `Host` 为站点域名、`X-Forwarded-Proto` 为 `https`、`X-Forwarded-For` 为实际客户端 IP（`$remote_addr`） |

同机代理转入容器时，来源通常是项目网络的网关。可在 Container Manager 的网络详情查看网关，或在项目目录执行以下命令。

```sh
docker inspect -f '{{range .NetworkSettings.Networks}}{{println .Gateway}}{{end}}' "$(docker compose ps -q web)"
```

确认代理实际来源后，将这个单独的 IP 写入 `.env` 的 `OURSTORY_TRUSTED_PROXIES`，去掉行首的 `#`。在项目中重新部署或执行 `docker compose up -d` 以应用配置。网络重建后重新检查该 IP。代理应允许至少 21 MB 请求体，禁止公共缓存私密照片。

## 4. 验收与备份

1. 访问 `https://story.example.com/healthz`，返回 `ok` 表示站点和数据库已就绪。请使用实际站点域名。
2. 两人分别打开 `/login`，进入「后台 → 账号」修改初始口令。重新登录后，可以各自设置显示昵称和登录名。修改昵称无需退出。修改登录名需验证当前站点口令，随后本人所有设备都要用新登录名和原口令重新登录。到「群晖相册」分别绑定自己的 DSM 账号，之后修改站点登录名无需重新绑定。出现 HTTPS 提示时，检查反向代理头和受信任代理 IP。
3. 用一个账号发布一篇带照片的日记，用另一个账号查看预览并点击原图。站点不会改动已有的群晖共享设置。
4. 在「后台 → 数据备份」立即备份。默认命名卷分别保存站点数据和密钥（`/data`）、站点备份（`/backups`）。将整个备份目录复制到独立存储，另行备份 Synology Photos 原图。

升级前验证备份，保留项目名、已有数据卷和 `.env`。切换到新版 Compose 时，检查 `OURSTORY_IMAGE` 是否仍覆盖版本，旧配置中的 `OURSTORY_PHOTO_CACHE_MB=0` 会继续禁用缓存。避免在同一数据卷上同时运行两个实例。请勿执行 `docker compose down -v`。详见[站点备份与恢复演练](https://github.com/chaos-lawyer/cc-our-story#群晖部署与备份)。
