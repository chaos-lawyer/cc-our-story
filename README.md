# ❤️ CC Our Story 情侣空间

<p align="center">
  <strong>把两个人的心动、回忆和约定，写进属于自己的小宇宙</strong>
</p>

<p align="center">
  <a href="https://github.com/chaos-lawyer/cc-our-story/actions/workflows/docker.yml"><img alt="Docker" src="https://github.com/chaos-lawyer/cc-our-story/actions/workflows/docker.yml/badge.svg"></a>
  <a href="https://github.com/chaos-lawyer/cc-our-story/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/chaos-lawyer/cc-our-story?display_name=tag&sort=semver"></a>
  <a href="LICENSE"><img alt="MIT License" src="https://img.shields.io/github/license/chaos-lawyer/cc-our-story"></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet">
  <img alt="Docker" src="https://img.shields.io/badge/Docker-ready-2496ED?logo=docker&logoColor=white">
</p>

<p align="center">
  <a href="https://keeleycenc.com"><strong>上游在线体验</strong></a> ·
  <a href="#-本地部署">快速开始</a>
  <a href="https://github.com/chaos-lawyer/cc-our-story/releases/latest">下载最新版</a> ·
  <a href="https://github.com/chaos-lawyer/cc-our-story/pulls">提交改进</a>
</p>

[![CC Our Story 首页：深色与浅色主题预览](screenshot.png)](https://keeleycenc.com)

本仓库基于 [keeleycenc/cc-our-story](https://github.com/keeleycenc/cc-our-story) 扩展了群晖 Photos 双账号、回忆和站点备份功能。群晖用户可下载 [Release 中的 synology.zip 部署包](https://github.com/chaos-lawyer/cc-our-story/releases/latest)，按[群晖镜像安装指南](docker/synology.md)部署。

基于 ASP.NET Core Razor Pages、Entity Framework Core 和 SQLite，支持最低1 核 2G 的轻量服务器上 Docker 一键部署

## ✨ 功能

- 首页展示彼此的信息、相伴时间和最近留下的回忆。在「后台 → 站点设置 → 首页 → 两人位置」可选择男左女右（默认）或女左男右。头像、昵称、个性短句和「想你」次数跟随本人一起移动。
- 心动：男女主记录「想你」，路过的访客送上祝福
- 「点点滴滴」用作者头像标记时间轴，昵称和日期并排显示。首页的「最近的点点滴滴」「那年今日」、回忆卡片和日记详情也显示原作者的当前头像和昵称。未设置头像或加载失败时，显示昵称首字。
- 纪念日：记住每一个特别的日子，不错过下一次重逢
- 留言：登录用户和访客都能写下想说的话，也可以彼此回复
- 心意商城：把想为彼此做的事挂成心愿，用心意兑换、由对方履约确认
- Web Push / Email 通知：两条渠道可独立开启或同时使用，TA 的每一刻更新都不会错过
- LLM 氛围组：基于大语言模型的虚拟氛围组功能
- 内容保护：重要的记录可以上锁，私密的纪念日只留给彼此
- 后台支持写记录、管理纪念日和留言、查看已有附件、修改站点设置，以及管理自己的登录名、昵称和口令
- 深浅色：默认跟随系统，也可以手动固定喜欢的配色
- 群晖封面和正文按需加载缩略图和预览图，已有本地附件继续使用 WebP 派生图
- 点击日记照片后查看原图，滑动查看下一张时保留预览，避免等待时出现空白
- [两个人的回忆](#两个人的回忆)汇总共同相册、时间轴、那年今日、日记日历、离线地图和年度回顾
- [群晖相册](#群晖-synology-photos-双账号选图)支持双账号选图、上传原图到各自的个人空间和独立裁剪头像
- 后台图片库保留旧版的本地和阿里云 OSS 附件管理功能
- 内联图标：使用 [Lucide](https://lucide.dev) 图标子集，不依赖任何 CDN
- 心有灵犀：私密资产，通过同步回答、默契测试与专属回忆，见证两个人逐渐靠近的每一次共鸣
- 花信如期：私密资产，记录女友经期，提供周期参考、每日状态补充与模型小结

## 在手机上使用

- 登录后可从底栏「首页、日记、写一篇、回忆、更多」切换。在首页的「更多」里，可为这台设备固定两个常用入口。平板采用顶部入口，电脑保留横向导航。访客只看获准开放的项目。
- 从「回忆 → 日记日历」选择日期可以补写。日记列表支持按年份和作者筛选。看大图时可切换「省流量」，只看预览，需要时再取当前照片原图。
- 登录默认只保持本次会话。切回页面时会核对账号，未通过前遮住原页。请用原账号重新登录并核对后继续。断网重试页没有离线正文或图库。
- 后台菜单按内容、互动和管理分组。站点访问范围要单独确认。离开编辑中的站点设置、花信补充或氛围组表单前，请按页面提示处理尚未保存的修改。

### 布局开关与升级

三个开关默认开启。在 Compose 的 `.env` 中可将 `MOBILE_NAVIGATION`、`MOBILE_EDITOR`、`MOBILE_PICKER` 分别设为 `false`，重新创建容器后使用兼容布局。直接运行 .NET 时对应环境变量为 `Mobile__Navigation`、`Mobile__Editor` 和 `Mobile__Picker`。关闭布局后仍执行服务端提交意图、版本、权限和收件设备隐私校验。

本次新增 `MomentSubmissions` 和 `PrivatePushPreviews` 两个迁移，升级前请按[备份与恢复演练](#自动备份和恢复演练)保留密钥、配置、数据库及附件。升级前先确认页面已保存，旧表单需重新打开后再提交。不要用旧快照直接覆盖升级后产生的日记。见[移动端回归说明](tests/mobile/README.md)。

## 🧩 权限模型

**默认全站私密，包括从旧版本升级的站点。** 未登录访问页面会跳转登录。日记、旧本地附件、派生图、站内头像和业务接口都受保护。登录页、静态资源、健康检查仍可访问。已公开的第三方图片、OSS 直链和他人已下载的内容不受此开关控制。

在「后台 → 站点设置」内单独切换访客访问，切换前请先保存页面中的其他修改。访客开启后，公开文本、站内头像和旧附件可以再次被访问。草稿和群晖日记照片始终不向访客开放。

| 身份 | 有账号 | 能做什么 |
| --- | --- | --- |
| 男主 | ✅ | 可见自己的草稿及双方已发布的记录，包括上锁记录 |
| 女主 | ✅ | 可见自己的草稿及双方已发布的记录，包括上锁记录 |
| 访客 | ❌ | 默认需要登录。开启访客访问后，可按站点设置访问公开内容 |

数据库里永远只有两行用户。访客没有账号，靠一串指纹（IP + UA + 站点密钥的哈希）区分，不存原始 IP

### 修改自己的昵称和登录名

两人分别进入「后台 → 账号」，只能修改自己的信息。`boy` 和 `girl` 是初始登录名。

- **显示昵称**用于首页和日记，长度为 1 至 32 个字符。保存后立即生效，无需重新登录。
- **登录名**支持中文，长度为 1 至 32 个字符，不能包含空白或以短横线开头。两个账号的登录名不能相同，英文字母不区分大小写。
- 修改登录名时，输入当前站点口令。保存后当前设备立即退出，其他设备下次访问时也要用新登录名和原口令重新登录，包括勾选过「保持登录」的设备。对方的登录、已有日记、头像和群晖绑定均不受影响。

## 📂 目录结构

```bash
CC.OurStory/
├─ .github/workflows/          # 手动检查和群晖版本发布
├─ docker/Dockerfile           # 运行镜像
├─ src/                        # 源代码
│  ├─ OurStory.Core/           # 领域模型、设置契约、通用工具（不依赖任何框架）
│  ├─ OurStory.Data/           # EF Core + SQLite：DbContext、映射、迁移
│  ├─ OurStory.Services/       # 业务服务
│  └─ OurStory.Web/            # ASP.NET Core 站点
│     ├─ Pages/                # 前台页面
│     ├─ Areas/Admin/Pages/    # 后台
│     ├─ Api/                  # 心动与通知接口
│     ├─ Infrastructure/       # 图标、令牌、访客指纹、通知投递等
│     └─ wwwroot/              # 样式脚本、manifest 与 Service Worker
├─ tests/OurStory.Tests/       # 单元测试
├─ compose.yaml                # 一键起站配置文件
├─ Directory.Build.props       # 全解决方案共用的属性与包版本
├─ global.json                 # 锁定的 SDK 大版本
└─ OurStory.sln
```

分层是单向的：`Web → Services → Data → Core`

## 🧪 本地部署

### 需要什么

- [.NET SDK 10](https://dotnet.microsoft.com/download)（`dotnet --version` 应当是 10.x）
- 想用 Docker 的话，装个 Docker Desktop 就够了

### 方式一：dotnet watch（开发时用这个）

```powershell
# 改 `.cshtml`、`.cs`、`wwwroot` 下的样式脚本都会立刻生效，不用停掉重开，浏览器还会自己刷新
dotnet watch --project src/OurStory.Web
```

打开 <http://localhost:5080>。移动端需要访问的话需加 `--lan` 开启局域网监听：

```powershell
# 日志会打印内网地址。可指定端口：--lan 8080。Docker 不受此开关影响
dotnet watch --project src/OurStory.Web --lan
```

第一次启动会自动建库，并创建 `boy` / `girl` 两个账号。**口令是随机生成的，只在启动日志里出现这一次**

```text
warn: OurStory.Web.Infrastructure[0]已创建 Boy 账号：登录名 boy，初始口令 xxxxxxxxxxxxxx —— 这串口令只在这里出现一次，登录后请到后台改掉
```

然后到 <http://localhost:5080/login> 登录，后台在 <http://localhost:5080/admin>

### 方式二：Docker 一键起站

```powershell
Copy-Item .env.example .env
docker compose up -d --build
```

打开 <http://localhost:8080>。两个账号的初始口令是随机生成的，从日志查看：

```bash
docker compose logs web
```

## 🚀 远端部署

### 方式一：Docker（推荐）

群晖可使用 [Release 中的部署包](https://github.com/chaos-lawyer/cc-our-story/releases) 拉取私有镜像，具体操作见[预构建部署说明](docker/README.md)。[Docker 工作流](.github/workflows/docker.yml) 仅在推送新的版本标签时构建镜像并发布部署包。普通提交和 PR 不触发构建。需要单独跑测试时可在 Actions 中手动运行 Docker。

自行构建时需要启用 BuildKit。把项目目录放到服务器，参照 [Docker 一键起站](#方式二docker-一键起站) 构建。Compose 默认只向宿主机的 `127.0.0.1:8080` 发布服务。使用群晖时请先阅读[反向代理与备份配置](#群晖部署与备份)。

### 方式二：本地编译后部署到服务器

在本机打包：

```powershell
dotnet publish src/OurStory.Web -c Release -o dist
```

服务器上装了 .NET 10 运行时的话，把 `dist/` 整个传上去，然后：

```bash
dotnet OurStory.Web.dll
```

服务器上什么都没装，就打一个自带运行时的包（不需要目标机装任何东西）：

```powershell
dotnet publish src/OurStory.Web -c Release -r linux-x64 --self-contained true -o dist
```

把 `dist/` 目录上传到服务器后执行 `chmod +x OurStory.Web && ./OurStory.Web`。后续 Release 仅提供群晖部署包及其校验文件。

站点默认监听 5000 端口，想换用 `ASPNETCORE_HTTP_PORTS=8080`。长期跑建议交给 systemd：

```ini
# /etc/systemd/system/ourstory.service
[Unit]
Description=CC Our Story
After=network.target

[Service]
WorkingDirectory=/srv/ourstory
ExecStart=/srv/ourstory/OurStory.Web
Restart=always
RestartSec=5
User=www-data
Environment=ASPNETCORE_HTTP_PORTS=8080

[Install]
WantedBy=multi-user.target
```

`WorkingDirectory` 一定要写：`App_Data` 是相对当前工作目录解析的，不写的话 systemd 会用 `/`，数据库就跑到根目录去了。不想操心这个就加一行 `Environment=OURSTORY_DATA_DIR=/srv/ourstory-data`，写绝对路径

### 升级

**Docker 升级前先备份原数据卷，保留原项目名、卷映射与 .env。** 检查新版回环端口和受信任代理设置。如果用下载的源码包，请解压到新目录并沿用旧数据卷。使用 Git 管理的部署再按下面的方式拉取更新。不要执行 `docker compose down -v`。数据库升级前会额外生成快照，失败时停止迁移。从未支持登录失效检查的版本升级后，双方需要重新登录本站。

```bash
git pull
docker compose up -d --build
```

通过 systemd 直接运行时，先把新编译的自带运行时文件上传到 `/srv/ourstory-new/`。停止服务并备份后再更新程序文件。

```bash
systemctl stop ourstory
cp -a /srv/ourstory/App_Data /srv/backup/App_Data-$(date +%F)   # 备份
cp -a /srv/ourstory-new/. /srv/ourstory/
chmod +x /srv/ourstory/OurStory.Web                             # 自带运行时的包才需要
systemctl start ourstory
```

### 放在 Nginx 后面

```nginx
server {
    listen 443 ssl;
    ssl_certificate     /etc/nginx/tls/fullchain.pem;
    ssl_certificate_key /etc/nginx/tls/privkey.pem;
    client_max_body_size 21m;
    server_name our.example.com;

    location / {
        proxy_pass         http://127.0.0.1:8080;
        proxy_http_version 1.1;
        proxy_set_header   Host              $host;
        proxy_set_header   X-Real-IP         $remote_addr;
        proxy_set_header   X-Forwarded-For   $remote_addr;
        proxy_set_header   X-Forwarded-Proto $scheme;
        proxy_set_header   Upgrade           $http_upgrade;
        proxy_set_header   Connection        keep-alive;
    }
}
```

## 群晖部署与备份

### Container Manager 和 HTTPS

1. 将包含 `compose.yaml` 的目录作为项目目录。新安装时复制 `.env.example` 到 `.env`。升级时先确认 `/data` 指向原来的 `ourstory_data` 卷。不要给容器挂载整个家庭目录、Photos 图库或 Docker 套接字。
2. 在 DSM 反向代理中将站点的 HTTPS 域名转到 `http://127.0.0.1:8080`。覆盖传入的 `Host`、`X-Forwarded-Proto` 和 `X-Forwarded-For`，分别传站点主机名、原请求协议和真实客户端地址。上传请求上限至少 21 MB。预览和原图均禁止代理公共缓存。若代理在其他机器，按需将 `HTTP_BIND` 设为指定内网地址，并限制端口来源。
3. 应用只信任回环和 `OURSTORY_TRUSTED_PROXIES` 中列出的**最后一跳** IP，多个地址以逗号分隔。宿主机代理转入容器时，来源常为 Docker 网关。可用以下命令查看候选地址，确认与代理实际来源一致后再填入 `.env` 并重建容器。不要填写访客 IP，也不要信任整个网段。网络重建后重新核对。

```bash
docker inspect -f '{{range .NetworkSettings.Networks}}{{println .Gateway}}{{end}}' "$(docker compose ps -q web)"
docker compose up -d --build
```

4. 用 HTTPS 访问站点。如果绑定页仍提示需 HTTPS，检查代理来源和协议头。设置 `OURSTORY_SYNOLOGY_URL` 时建议使用能在容器内解析到 NAS 内网地址、证书可信且名称匹配的 DSM 域名，避免照片请求绕行公网。站点和 DSM 使用不同的反向代理目标。
5. 首次口令出现在容器启动日志中，请限制日志访问并尽快分别修改。修改登录名、修改或重置口令后，该账号的旧登录都将失效。站点登录、群晖绑定、单篇解锁分别按客户端 IP 每分钟最多 10 次，修改登录名和口令合计每个 IP 每分钟最多 10 次，超限返回 HTTP 429。Docker 日志轮转为 3 份，每份 10 MB。容器每两分钟检查 `/livez`，排查数据库连接可访问 `/healthz`。每日纪念日和花信提醒启动时检查一次，之后每 5 分钟检查一次，即时推送保持原流程。

代理配置可参考 [ASP.NET Core 代理与转发标头](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0) 和 [Docker 端口发布](https://docs.docker.com/engine/network/port-publishing/)。

### 自动备份和恢复演练

- 进入「后台 → 数据备份」查看结果或立即备份。按站点时区每日 03:00 做 SQLite 在线备份，停机错过后补做一次。日常和手动备份保留 30 天，升级前快照另保留最近 5 份。备份含数据库、配置、数据保护密钥、头像、上传回执和旧本地附件。数据文件与密钥放在一起，请像保护原站点一样限制访问。
- Compose 将 `/backups` 映射到独立的 `ourstory_backups` 卷。也可用 `BACKUP_VOLUME=/volume1/docker/cc-our-story-backups` 映射到独立非公开目录，预先赋予容器内 `app` 用户读写权限。非 Docker 部署可设置绝对路径 `OURSTORY_BACKUP_DIR`，默认使用数据目录下的 `backups`。请勿放进 `wwwroot` 或 `uploads`。
- **请复制整个备份根目录到独立存储。** 各快照共享 `upload-objects` 中的去重附件。仅复制一个快照目录可能无法恢复附件。站点备份不含群晖图库和 OSS 原图。请另用 [Hyper Backup 保护 Synology Photos](https://kb.synology.com/en-us/DSM/help/SynologyPhotos/backup_and_restoration?version=7)，同时备份外部存储。
- 查看快照名后，将下面的示例目录换成实际的 `daily-…`、`manual-…` 或 `upgrade-…` 路径。第一条校验命令在临时目录验证清单、配置和 SQLite 完整性，完成后清理。第二条将已验证的副本留在指定的全新目录，便于演练。请预留完整恢复所需空间。

```bash
docker compose exec web ls /backups
docker compose exec web dotnet OurStory.Web.dll --verify-backup /backups/daily-实际快照名
docker compose exec web dotnet OurStory.Web.dll --verify-backup /backups/daily-实际快照名 /data/restore-check
```

正式恢复时，先保留现有数据卷并停止原应用。将验证过的副本完整复制到**新的**数据卷根目录，确保应用用户可以读写，再以匹配的站点版本挂载新卷为 `/data`。核对日记、双方账号和照片引用后再切换流量。请勿在运行中的数据库上覆盖文件，保留 `keys` 以解密已有副本和照片引用。恢复旧快照会带回旧口令和绑定状态，按需重置口令、重新登录群晖。

## 群晖 Synology Photos 双账号选图

两人分别绑定自己的 DSM 账号，在「点点滴滴」里选图、上传或设置封面，也可给自己的站内账号换头像。继续使用原有的个人空间和私密相册，无需启用共享空间、生成公开链接或挂载 `/homes`。浏览、裁剪、发布日记都不会改动 NAS 上的照片。仅在你主动上传原图时，网站才会写入照片、按需创建目录，并按你的选择加入相册。网站不会更改群晖的共享设置。

### 部署

1. 确认两人都能单独登录 Synology Photos。要在「与我共享」中看到对方的相册，请使用邀请 DSM 用户的方式分享。单独发来的公开链接不会自动出现在这里。
2. 在 `.env` 中填写容器能访问的 DSM 根地址。留空时关闭群晖选图与上传，本地选图裁剪头像仍然可用。不要填写 Photos 分享链接、密码或会话标识。

   ```dotenv
   OURSTORY_SYNOLOGY_URL=https://nas.example.com:5001
   ```

3. 使用容器信任的 HTTPS 证书。站点也需要通过 HTTPS 打开，反向代理应设置 `X-Forwarded-Proto`。仅本机回环地址可用 HTTP 测试。容器内的 `localhost` 指容器自身。上传单张 20 MB 原图时，反向代理的请求体大小上限应至少为 21 MB。
4. 运行 `docker compose up -d --build`。使用 Container Manager 时也可在项目中设置同名环境变量并重新构建。升级已有站点前请备份数据卷，启动时会自动运行必要的数据库迁移。请妥善保管 `/data` 中的数据库和数据保护密钥。
5. 双方分别用自己的站内账号打开「后台 → 账号 → 群晖相册」，绑定本人 DSM 账号。开启两步验证时填写动态验证码。站点保存账号、群晖用户标识和加密的登录会话，不保存密码或验证码。

### 各自更换头像

1. 登录自己的站内账号，打开「后台 → 账号 → 我的头像」，点「从群晖选图」或「本地选图」。拖动照片、缩放，确认圆形预览后再保存。手机浏览器无法解码本地 HEIC 时，可以从群晖选择预览图或改用 JPEG。
2. 站内头像跟随全站访问设置。网站仅将圆形区域重新编码为 512 × 512 的 WebP，去除拍摄信息，保存在 `/data/avatars`。允许访客访问后，访客通过头像地址只能获取当前缩略图。解除群晖绑定、会话过期或原图被删除后，已保存的头像仍可显示。
3. 本地选图时，「同时上传原图到我的群晖个人空间」默认关闭。勾选后，网站先保存头像，再单独上传未经裁剪的原图。原图上传失败不影响头像。
4. 两人分别管理自己的头像。旧版填写的头像地址会保留，手填图片地址和恢复文字头像的入口也移到了「我的头像」。手填地址会将该地址发送给能访问页面的浏览器，图片不会经过裁剪或去除元数据。

### 手动上传到自己的群晖

- 写日记时点「上传到群晖」，选择多张后确认上传原图。收到照片编号后会自动选中，可插入正文或设为封面。单批和已选照片合计最多 30 张，按顺序逐张上传，显示单张进度和失败项重试。单张最大 20 MB，支持 JPEG、PNG、GIF、WebP、HEIC、HEIF、AVIF，实际能否索引和预览取决于套件版本和格式支持。更大的文件可先通过 Synology Photos 存入个人空间，再从日记里选取。
- 原图按当前登录账号的绑定存入个人空间的 `PhotoLibrary/OurStory/YYYY/MM` 文件夹（站点时区的上传年月），使用新文件名，原始数据可能含拍摄位置、时间等信息。默认仅存入图库，也可以同时加入自己创建、尚未共享的手动相册。无法确认归属和共享状态的相册不会列出。群晖上已有的自动归类、同步和共享规则仍然生效。
- 上传原图会立即写入群晖。取消编辑、删除日记、更换头像或解除绑定都不会删除群晖上的原图。若提示索引中、加入相册未确认或网络中断，请先查个人空间和目标相册，避免重复上传。网站不会自动重传。对于大相册，加入后仅检查前 1,000 条记录，未查到时会提示核对。
- 站点按绑定保存最近 1,024 条加密上传回执，按文件内容防重。未返回编号的待索引照片保护 30 分钟。重复上传不会再次修改相册。此功能不扫描已有图库，上传结果不明时仍需先核对。
- 网站中转上传请求，不把原图写入本站公开附件库。日记、纪念日、商城和图片库均已关闭通用附件上传。旧版上传的本地或 OSS 图片仍可显示，后台「图片」保留查看、复制链接和删除未引用附件的功能。头像裁剪和保存独立运行。

### 大照片的加载方式

| 使用场景 | 加载的内容 |
| --- | --- |
| 首页、列表封面、相册选图 | 群晖缩略图（`m`） |
| 正文、编辑器预览 | 群晖大预览（`xl`），图片靠近可视区域时加载 |
| 点击正文图片、滑动到下一张 | 显示已有预览，同时请求当前照片的原图，解码成功后替换 |

查看器不会提前下载其他群晖照片的原图。网站先校验原图格式，再流式转发，不需要把整张照片读入内存，查看已有照片时也不再受原来的 24 MB 限制。原图可能包含位置等拍摄信息。HEIC 等无法直接显示的格式、相册不允许下载或原图加载失败时，查看器会保留已加载的预览并提示。

单页最多同时加载 5 张预览或缩略图，滚出可见范围会取消尚未完成的请求。服务器合并同一会话中相同的小图请求，全站最多同时读取 6 张小图和 2 张原图。关闭或切换大图时取消不再需要的请求。

群晖日记照片的各个规格都会检查当前访问权限。响应禁止缓存。服务器图片内存缓存 `OURSTORY_PHOTO_CACHE_MB` 默认开启，按需使用，默认上限 64 MB，最高 500 MB。显式设为 0 可关闭，旧版 .env 中已有的 0 仍然生效。选图缩略图最多缓存 10 分钟、封面 24 小时、正文预览 6 小时。复用前再次检查站内权限和群晖照片版本。重启后清空，不缓存原图。关闭查看器后重新打开，可能重新请求原图。使用反向代理时，请保留这些私密图片响应的缓存控制头，不要对 `/private/photos/` 启用公共缓存。

### 日记选图与查看

- 在自己的日记里点「照片」或「从群晖选图」，个人照片默认按日记发生日期筛选。可以切换前后一天、指定日期或全部日期，也可以浏览我的相册和与我共享的相册。每次最多选 30 张，收起后在本页仍能继续挑选。插入前可调整顺序、指定封面，封面留空时自动取正文首图。未知结果先核对群晖，避免重复上传。选图窗口中的临时凭据有效两小时，尚未保存的临时引用有效 24 小时，成功自动保存或正式保存后保留所用引用。
- 每张站内引用只属于一篇日记。跨日记使用同一张照片时请重新选择。含群晖照片的记录由原作者编辑、发布和删除。
- 草稿的文字、封面和群晖配图仅作者可见。发布后，对方用自己的站内账号即可查看选中的照片，无需先在群晖分享。访客即使输入了单篇密码，也看不到这些照片。开启访客访问后，需要保护已发布的正文时请设置单篇访问密码。历史附件沿用原有站内地址，不能按草稿单独保护，私密配图请从群晖选取。
- 日记中的群晖照片通过作者的群晖会话读取。网站不会将群晖照片发送给 AI 氛围组。
- 撤回为草稿、删除日记或从正文和封面移除照片后，对方不能再通过该引用取图。已下载的内容无法收回。原图删除、群晖不可访问或授权失效时，站内照片也可能无法显示。
- 首页和后台总览会提示自己的绑定异常。「后台 → 账号 → 群晖相册」可暂停访问，保留已有引用。暂停或会话过期后，在原服务器使用同一 DSM 账号重新登录即可恢复仍可访问的照片。只有确认「彻底删除绑定」才会删除该绑定的引用，此后需重新选图。
- 打开自己的记录，在编辑页点「检查群晖照片」，可逐批检查上次正式保存的封面和正文缩略图，定位异常位置并手动更换。检查不改动内容，缩略图可读不代表原图有下载权限。

### 自动保存与继续写

- **私人副本**只记录编辑进度。**存为草稿**会生成正式记录，仅本人可见。在「下一步」中核对日期、图片、访客可见范围和留言，再点「确认发布」。访问密码仅限制访客。
- 修改已发布日记时，可选择「稍后继续」保留副本，或核对后更新原文。要取消分享，在「更多设置」里单独确认「撤回为草稿」。更新不会再次发送新日记通知。
- 请求结果不明时，先在原页面核对回执。重复递交同一操作会复用已保存的结果。遇到冲突请保留原页，打开最新版本后手动合并。

新建或修改自己的日记时，停笔约 1.5 秒自动将编辑副本加密保存到站点数据库。副本包含标题、正文、顺序、封面、日期和发布设置，不触发通知或发布。再次登录后从「后台 → 点点滴滴 → 继续写」恢复或丢弃副本。编辑已发布记录时，对方只看到上次正式保存的版本。两端同时修改同一份副本或原文已更新时会暂停保存，提示先复制改动。

浏览器切到后台时会尝试立即保存。断网时请保留页面，等联网后出现「私人副本已保存」和时间后再离开。不会将正文和访问密码长期写入浏览器。尚未插入正文或设为封面的选图、未完成的上传队列不会随副本保存。

本功能使用 DSM 7 的 Photos 接口，兼容性取决于套件版本。上传和相册接口参考了[社区记录的实机请求](https://github.com/cmeans/mcp-synology/blob/main/docs/specs/photos-module-spec.md#5-upload_photos)。首次部署建议双方各用一张无敏感信息的照片验证上传目录、相册归属、头像和日记可见性，再用受邀相册中的照片验证预览和大图。

## 两个人的回忆

登录后点击导航栏的「回忆」，也可从「点点滴滴 → 共同相册」进入。即使站点允许访客，回忆页也只对登录账号开放。全部视图按站点时区和日记发生日期统计。仅汇总已发布的记录，私人草稿和正在编辑的副本不会进入回忆。

| 入口 | 用法 |
| --- | --- |
| 共同相册 | 自动汇总日记里的群晖照片和旧版站内附件，按年份筛选。点击缩略图按需查看原图，点击标题打开对应日记。重复引用的照片可展开关联日记列表。 |
| 照片时间轴 | 按发生年月倒序排列，月标题可跳转到对应月份的日历。 |
| 日记日历 | 切换年月，点击有记录的日期查看当天全部日记。优先用日记封面，无配图的日期仍会标出。 |
| 那年今日 | 显示往年同月同日的日记和配图。首页有匹配时显示最近三篇。2 月 29 日只在闰日匹配。 |
| 回忆地图 | 展示双方各自主动导入的约略位置，支持缩放、拖动、地点聚合和日记跳转。 |
| 年度回顾 | 按年查看日记、记录天数、照片、旅行日记、双方写作数量、每月分布和公历或农历纪念日。 |

共同相册直接复用原有引用，不扫描 NAS 图片库，不创建新相册，不复制原图，也不更改共享权限。相册和年度回顾在筛选范围内按来源合并，时间轴在每个月内合并。同一绑定在个人图库与自建相册里选中的同一张照片可合并。不同绑定和受邀相册按来源隔离。旧附件以站内路径合并，外部图片链接不会自动加载到相册。暂停群晖访问后，该绑定的照片和地图位置会隐藏，恢复同一绑定后重新显示。失效引用可从日记编辑页检查。

编辑日记时勾选「旅行日记，计入年度回顾」即可标注旅行。统计单位为篇，同一次旅行写了三篇游记会计为三篇。旧日记默认不勾选，可以逐篇补充。填写地点不会自动授予读取照片位置的权限。

### 位置授权和撤回

1. 打开「回忆 → 回忆地图 → 管理我的照片位置」，找到自己已发布的日记，勾选授权并点击「导入位置」。日记编辑页也有入口。默认不自动读取 GPS。
2. 只查询这篇日记中能核实属于本人 DSM 账号的照片元数据，跳过受邀相册、缺失定位或归属不明的照片。群晖返回的坐标保留两位小数后加密存入站点数据库，不保留精确坐标。这个精度仍可能透露所在街区，请谨慎授权。导入不会下载原图。按需查看原图时，原文件仍可能包含完整拍摄信息。
3. 新增的照片需再次授权，「重新导入并替换」会用当前结果替换本篇原有位置。点击「撤回本篇位置」可清除已保存的位置。撤回为草稿、删除日记、移除照片引用或彻底删除绑定也会清除相应位置。已产生的历史备份遵循原保留期。地图位置是主动导入时的副本，群晖侧之后修改元数据不会自动同步。
4. 地图采用[本地 Natural Earth 底图及数据说明](src/OurStory.Web/wwwroot/assets/maps/README.md)，无需地图密钥，不向外部地图服务发送坐标，适合浏览区域和城市。定位取决于 DSM 与 Photos 版本及照片本身，可参考[社区记录的单张照片接口](https://github.com/cmeans/mcp-synology/blob/main/docs/specs/photos-module-spec.md#3-get_photo)。

## 🔔 通知

本站支持浏览器标准 Web Push 与 SMTP Email 两条通知渠道。两条渠道彼此独立，任一渠道暂时不可用都不会阻止另一条继续投递

**前提**：站点必须使用 HTTPS（本地调试 `http://localhost` 亦可）。反代请配好证书，否则浏览器不会授予通知权限

### Web Push 隐私

新旧设备默认只显示「你有一条新动态」。可在「接收通知的设备」内单独开启详情。退出站点后该设备仍可能收到通知，请勿在共用设备上显示详情。设备被另一账号重新登记时会恢复隐藏。邮件偏好独立设置。

通知链接只允许原收件人登录后在 7 天内打开。已打开目标页时只切换焦点，普通浏览器尽量新开窗口，独立窗口提供「查看」和「稍后」，不强制替换正在编辑的页面。服务更新不会自动刷新当前页面。

### Web Push 开通步骤

**需要双方各自操作一遍：**

1. **iOS 强制（Android 和 PC 端跳过此步）**：iPhone/iPad 需先用 Safari 打开站点，点击「分享 → 添加到主屏幕」，之后从主屏幕图标进入
2. 进入「后台 → 通知」，打开「本机通知」，浏览器弹出权限框时选择「允许」
3. 勾选需要接收的通知项，保存

每台设备（手机、平板、电脑）需单独开通，已开通设备统一列出，可随时移除

### Email 开通步骤

1. 站点管理员进入「后台 → 站点设置 → 邮件通知」，填写 SMTP Host、端口、加密方式、账号、密码或授权码、发件地址及站点公开地址并启用服务
2. 双方各自进入「后台 → 通知」，填写自己的接收邮箱，可先发送测试邮件确认投递
3. 在接收渠道中勾选 Email；Topic 偏好会同时作用于 Email 与 Web Push

SMTP 发送基于 MailKit，支持不加密、STARTTLS 与 SSL/TLS，可用于 QQ 邮箱、163、Gmail、Outlook 或自建 SMTP

### 注意事项

- **VAPID 密钥**（站点在浏览器端的身份标识）首次启动自动生成，保存在数据目录的 `ourstory.json` 中。**请勿修改**，否则所有已授权设备将集体失效
- 若配置文件为只读挂载，启动日志会提示通知功能不可用
- 同一浏览器只存一份推送订阅。多账号切换登录时，订阅归属**最后点开启**的账号，另一账号设备列表会清空——属浏览器限制，非站点问题。通知页会标明当前归属。多人需各自收通知请用不同浏览器
- 订阅保留在浏览器中，清空服务端设备记录不会自动退订。如页面提示「服务端没有这台设备的订阅」，点击开启重新登记即可，无需手动撤销浏览器权限
- **Chrome 首次读取通知状态可能很慢**（要连 Google 的推送服务，网络不通时能卡一两分钟），Edge 走 Windows 通知服务则很快

## 🫂 氛围组

- 发布「点点滴滴」后，它们会隔几分钟到几小时偶尔留下一两句，也可以回复评论，让情侣空间更有生活气息
- 只要兼容 **OpenAI Responses 协议**就能接入：官方、第三方服务或自建网关都可以，不绑定具体厂商

### 添加角色

进入「后台 → 氛围组 → 添加角色」：

| 配置项 | 说明 |
| --- | --- |
| 名字、头像、人设 | 定义角色是谁、什么性格 |
| 服务地址 | 例如 `https://api.openai.com/v1` |
| 模型、API Key | 配置实际使用的模型服务 |
| 会看图 | 支持时会结合动态图片一起理解 |
| 概率与延迟 | 控制留言、回复概率和随机等待时间 |

可以添加多个角色，每个角色使用不同的模型、服务和人设

### 注意

- 草稿不会发送给模型，上锁内容默认也不会发送
- 图片分析失败或模型不支持图片时，会自动降级为纯文本
- 每个角色不会在同一条记录下反复开新留言，避免刷屏
- 模型超时、限流或调用失败不会影响正常发布和留言
- 延迟任务丢失时，后台巡检会尝试补回近期遗漏的互动

## ❓ 忘记口令

站点没有「找回密码」的页面 —— 只有两个人用，加邮件找回不值当，而且多一个对外入口就多一处能被打的地方。重置放在命令行上：能敲到这条命令的人，本来就已经能读到数据库文件了

忘记登录名时，运行以下命令查看两个账号的当前登录名，无需重置口令。

```bash
# 本地 
dotnet run --project src/OurStory.Web -- --list-accounts 

# 容器 
docker compose exec web dotnet OurStory.Web.dll --list-accounts 

# 服务器 
cd /srv/ourstory && ./OurStory.Web --list-accounts
```

如果也忘记了口令，把下面的 `boy` 换成该账号的当前登录名。命令会生成一串随机口令，只显示一次。

```bash
# 本地
dotnet run --project src/OurStory.Web -- --reset-password boy

# 容器
docker compose exec web dotnet OurStory.Web.dll --reset-password boy

# 服务器
cd /srv/ourstory && ./OurStory.Web --reset-password boy
```

想自己指定就再带一个参数（至少 8 位）：`--new-password '新口令'`。维护命令执行完就退出，**不会**启动站点、不会占端口。`--help` 能看到全部

## 🗄️ 数据库

用 EF Core 迁移，启动时自动执行。改了实体之后生成新迁移：

```bash
dotnet tool restore
dotnet dotnet-ef migrations add 迁移名 --project src/OurStory.Data
```

## 😃 git commit emoji

| emoji | emoji代码 | commit 说明 |
| ----- | ----- | ----- |
| 🎉 | `:tada:` | 初次提交 |
| ✨ | `:sparkles:` | 新功能 |
| ⚡️ | `:zap:` | 性能改善 |
| 🐛 | `:bug:` | 修复 Bug |
| 🚑️ | `:ambulance:` | 紧急修复 Bug |
| 🎨 | `:art:` | 改进代码结构/代码格式 |
| 🚚 | `:truck:` | 移动或重命名文件、目录、命名空间等 |
| 💄 | `:lipstick:` | 更新 UI 和样式文件 |
| 🔥 | `:fire:` | 移除代码或文件 |
| 📝 | `:memo:` | 撰写文档 |
| 🚀 | `:rocket:` | 部署功能 |
| ✅ | `:white_check_mark:` | 添加或更新测试 |
| 🔒️ | `:lock:` | 更新安全相关代码 |
| ⬆️ | `:arrow_up:` | 升级依赖 |
| ⬇️ | `:arrow_down:` | 降级依赖 |
| 🔀 | `:twisted_rightwards_arrows:` | 合并分支 |
| ⏪️ | `:rewind:` | 回退到上一个版本 |
| 🔧 | `:wrench:` | 修改配置文件 |
| 🗑️ | `:wastebasket:` | 删除不再需要的代码或文件 |
| ✏️ | `:pencil2:` | 修正拼写或语法错误 |
| ♻️ | `:recycle:` | 重构代码 |
| 💩 | `:poop:` | 改进的(屎)坏(山)代码 |
| 👻 | `:ghost:` | 添加或更新 GIF |
| 👷 | `:construction_worker:` | 添加或更新 CI 构建系统 |
| 🥚 | `:egg:` | 添加或更新彩蛋 |
| 🏗️ | `:building_construction:` | 进行体系结构更改/重大重构 |
| 💡 | `:bulb:` | 在源代码中添加或更新注释 |

## 📄 许可证

项目代码使用 [MIT License](LICENSE)
