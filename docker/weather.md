# 和风天气 JWT 配置与迁移

新站默认关闭天气服务。开启后，服务器用 Ed25519 私钥自动签发短期 JWT，调用[和风实时天气](https://dev.qweather.com/docs/api/weather/weather-current/)。无需手动生成或定期粘贴令牌。手选日记天气始终可用。

**从彩云天气升级**时，站点开关、两人的偏好和历史日记都会保留。新版不读取或删除旧的 `caiyun.credentials`，也不使用 `OURSTORY_CAIYUN_*` 环境变量。未配置和风凭证时暂停实况查询。若原开关已开启，保存有效凭证后会恢复自动查询。想先测试，可在保存前关闭开关。

## 准备凭证

在[和风天气控制台](https://console.qweather.com/)创建或选择一个项目。已有该项目的 JWT 凭据和配套私钥时可以直接使用。首次配置时，在仓库外新建一个私有空目录，进入该目录后用 OpenSSL 3 生成密钥对。

```sh
umask 077
openssl genpkey -algorithm ED25519 -out ed25519-private.pem
openssl pkey -in ed25519-private.pem -pubout -out ed25519-public.pem
```

在「项目管理」中为该项目添加凭据，选择「JSON Web Token」。**只向和风上传 `ed25519-public.pem` 的完整内容**，保存后记下凭据 ID。私钥由自己的站点保管。详见[和风身份认证说明](https://dev.qweather.com/docs/configuration/authentication/)。

| 站点配置项 | 填写内容 |
| --- | --- |
| API Host | 控制台「设置」分配的[专属域名](https://dev.qweather.com/docs/configuration/api-host/)，以 `.qweatherapi.com` 结尾，不带协议、端口或路径 |
| 开发者 ID（`iss`） | 控制台「设置」中以 Q 开头的 10 位字母数字组合 |
| 项目 ID（`sub`） | 「项目管理」中的项目 ID |
| 凭据 ID（`kid`） | 该项目下与你上传的公钥对应的 JWT 凭据 ID |
| Ed25519 私钥 | `ed25519-private.pem` 完整内容，包含 `BEGIN PRIVATE KEY` 和 `END PRIVATE KEY` 两行，使用未加密的 PKCS#8 PEM 格式 |

## 在站点后台启用

1. 用任一主人账号通过 HTTPS 打开「后台 → 站点设置 → 天气服务」（`/admin/settings#weather`）。填写上表五项，点「保存凭证」。保存立即生效，开关状态不变。
2. 点「测试连接」。服务器用已保存的凭证查询一次北京市中心实况，消耗一次调用额度，不读取个人定位。两次测试至少间隔 15 秒。后台显示本次启动后的请求和成功次数，计费以和风控制台为准。
3. 测试成功后开启服务。两人各自在「账号设置 → 天气与动效」中选择常用城市、日记建议、首页雨雪和减弱动态。自定义城市时请用公共中心点，并核对坐标系。
4. 新写今天的日记，核对建议中的城市、获取时间和数据来源。点「采用」才会填写天气标签。可临时换城市或授权一次粗略定位。补写、预写、编辑和恢复草稿仍可手选。首页只按常用城市实况显示雨雪，不请求定位。

两位主人共用凭证，都能更换或清除。已保存的值不回填。更换时重新填写全部五项，保存会清空旧天气缓存。后台凭证优先于部署配置。展开「更换或管理凭证」，勾选确认并点「清除后台凭证」。如果部署配置有效，站点会恢复使用它，否则暂停查询。要停止自动查询，请关闭天气服务。

## 可选的部署配置

也可使用环境变量和只读文件。升级旧部署时，先确认 Compose 文件已包含新版的 `OURSTORY_QWEATHER_*` 变量。推荐只读挂载私钥。将下面一行加到 Compose 文件的 `services.web.volumes` 下，替换主机路径，保留原有数据卷和备份卷。确保容器内的 `app` 用户能读取私钥，限制其他用户访问。

```yaml
      - /private/path/ed25519-private.pem:/run/secrets/ed25519-private.pem:ro
```

在项目 `.env` 中填写实际域名、三个 ID 和容器内的私钥路径。以下值仅作示例。

```dotenv
OURSTORY_QWEATHER_API_HOST=example.xy.qweatherapi.com
OURSTORY_QWEATHER_DEVELOPER_ID=Q123456789
OURSTORY_QWEATHER_PROJECT_ID=PROJECT123
OURSTORY_QWEATHER_KEY_ID=KEY1234567
OURSTORY_QWEATHER_PRIVATE_KEY_FILE=/run/secrets/ed25519-private.pem
```

五项均支持在变量名后加 `_FILE` 指定容器内绝对路径。文件优先，指定文件不可读时不会回退到同名环境变量。也可直接注入 `OURSTORY_QWEATHER_PRIVATE_KEY`，支持多行 PEM 或用 `\n` 表示换行，但能检查容器环境的管理员也能看到私钥。修改部署配置后请沿用原项目和数据卷重新创建容器，再从后台测试连接。

## 排查与备份

- 保存成功表示格式通过检查。若[鉴权失败或访问被拒绝](https://dev.qweather.com/docs/resource/error-code/)，请核对服务器时间、专属域名、三个 ID、公私钥配对、权限和额度，再测试连接。遇到 429 时等待限流解除。网络超时时可继续手选天气。
- 站点使用 ASP.NET Core Data Protection 保护后台凭证，存入数据目录的 `qweather.credentials`，依赖同目录下的 `keys` 密钥环。站点自带备份不含凭证文件，整卷快照可能包含它。请保护数据卷并单独安全备份私钥。迁移后凭证不可读时会暂停查询，请重新填写或明确清除。
- 不要将私钥、令牌或实际部署配置放入仓库、镜像、截图和日志。避免在代理记录请求体、授权头或含坐标的上游 URL。

## 数据与核验

- [城市中心点选自 GeoNames cities15000](https://www.geonames.org/export/)，按 [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) 使用。选取 2026-12-30 版常见城市，补中文名称，转换并将经纬度取两位小数。按[和风坐标要求](https://dev.qweather.com/docs/resource/glossary/)，大陆使用 GCJ-02，其他地区使用 WGS84。大陆 WGS84 定位采用 [coordtransform](https://github.com/wandergis/coordtransform) 的正向换算方法，MIT 声明随源码保留。
- 服务器向和风发送精度约一公里的坐标，不发送日记内容、站点账号、城市名称或照片。临时定位不落库，个人偏好中的常用城市或自定义中心点会随私有数据库备份。
- 同一账号、相同粗略位置、同一站点日期的并发请求合并，常用位置的结果最多复用 15 分钟。原始响应不落盘。每个账号每 15 分钟最多发起八次查询，单次超时 3 秒。首页只在可见且启用时刷新。
- 开发验收可运行 `dotnet test tests/OurStory.Tests --filter FullyQualifiedName~WeatherTests` 和 `bash tests/mobile/run.sh weather`。本地模拟测试无法验证实际授权、真机定位或群晖外网连通性。
