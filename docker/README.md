# 群晖预构建镜像

仓库的 [Docker 工作流](../.github/workflows/docker.yml) 会为版本标签构建 Linux x86-64 和 ARM64 镜像。**首次使用前先确认对应版本已经成功发布。** 两种架构共用同一个镜像名，Docker 会按运行平台选择。32 位 ARM 机型不适用。

## 从 GHCR 部署

1. 取得同一版本的 [compose.image.yaml](../compose.image.yaml) 与 [.env.example](../.env.example)。新部署把后者复制成 `.env`，按[群晖部署与备份](../README.md#群晖部署与备份)设置 DSM 地址、反向代理和备份目录。已有站点请保留原来的 `.env`、项目名、数据卷和挂载目录。
2. 默认拉取 `ghcr.io/chaos-lawyer/cc-our-story:latest`。建议把工作流运行摘要中的 `OURSTORY_IMAGE=…@sha256:…` 复制到 `.env`，固定经过确认的镜像。也可按已发布的版本指定，例如 `OURSTORY_IMAGE=ghcr.io/chaos-lawyer/cc-our-story:v1.2.3`。使用其他仓库时要换成实际发布地址。
3. 私有镜像需要先以具有读取权限的账号登录 GHCR。命令行可运行 `docker login ghcr.io -u 你的GitHub登录名`，按提示输入具有 `read:packages` 权限的经典个人访问令牌。不要将令牌写入站点的配置文件。参见 [GitHub 容器仓库认证与权限](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-container-registry)。
4. 在群晖 Container Manager 项目中使用这份镜像版 YAML，或在同一项目目录执行以下命令。默认端口只供 NAS 本机访问，站点地址由 DSM 的 HTTPS 反向代理提供。

```bash
docker compose -f compose.image.yaml config --quiet
docker compose -f compose.image.yaml pull web
docker compose -f compose.image.yaml up -d --no-build
docker compose -f compose.image.yaml ps
```

只有镜像版 YAML 和 `.env` 就可启动，不需要把源码或 SDK 放到 NAS 上。照片预览缓存上限默认为 64 MB，原有的 `OURSTORY_PHOTO_CACHE_MB=0` 会继续关闭缓存。需要启用时请改成 `64` 并重新创建容器。

**升级前**请确认备份可用。修改目标版本后再次执行上述命令。切换部署方式时应更新原项目，避免两个容器同时运行在同一数据卷上。请勿使用 `down -v`。数据库已经迁移且旧镜像不兼容时，应配合对应的升级前快照恢复到新数据卷。

## 发布规则

| 操作 | GitHub Actions 执行内容 |
| --- | --- |
| 推送普通分支、更新 PR | 无自动构建 |
| 在 Actions 中手动运行 Docker | 执行应用测试、数据库迁移检查、前端资源检查和 Compose 配置对比。无镜像构建和发布 |
| 推送新的版本标签，如 `v1.9.0` 或 `v1.9.0-rc.1` | 上述检查通过后，验证容器启动，推送私有镜像，再创建 GitHub Release |

- 同一次发布只运行一轮应用测试。AMD64 容器启动检查和正式镜像构建使用同一个 Buildx 实例，复用已生成的构建层。临时构建数据随运行器释放，不上传 `.dockerbuild` 文件。
- 镜像使用版本号和 `sha-完整提交号` 两个标签。仅最高正式版本更新 `latest`。预发布版本单独标注，发布不会自动升级 NAS。
- Release 附件仅包含 `CCOurStory-版本号-synology.zip` 和 `SHA256SUMS.txt`。ZIP 内的 Compose 配置固定对应镜像版本。需要独立的 .NET 应用时，可按[本地编译说明](../README.md#方式二本地编译后部署到服务器)自行打包。
- 发布任务通过 GitHub 自带的 `GITHUB_TOKEN` 写入 GHCR 和 Release。请限制版本标签的创建权限，并在 GitHub Packages 中确认包的可见性和仓库访问权限。详见 [GitHub Actions 发布容器镜像](https://docs.github.com/en/actions/tutorials/publish-packages/publish-docker-images)。
- 从源码构建可继续使用根目录的 `compose.yaml`。Dockerfile 使用 [BuildKit 多架构构建](https://docs.docker.com/build/ci/github-actions/multi-platform/) 和 [.NET 交叉发布](https://devblogs.microsoft.com/dotnet/improving-multiplatform-container-support/)。
