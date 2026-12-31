# 手机布局与交互回归

从仓库根目录运行。需要 .NET 10 SDK、Node.js 22、npm 和 Bash。使用仓库指定的 Playwright Core，浏览器按需安装。

```sh
dotnet test OurStory.sln -c Release
dotnet tool restore
dotnet dotnet-ef migrations has-pending-model-changes --project src/OurStory.Data --configuration Release --no-build
npm ci --prefix tests/mobile --ignore-scripts
tests/mobile/node_modules/.bin/playwright-core install chromium webkit
npm test --prefix tests/mobile
OURSTORY_TEST_ENGINE=webkit npm test --prefix tests/mobile
```

`run.sh` 给每组测试启动独立空库和随机回环端口。进程只读取临时目录内的测试配置，两个测试用户的口令来自该次启动日志，结束时清理测试进程、日志、密钥和数据库。请保持 `127.0.0.1:19999` 空闲。照片通过合成样本、请求拦截和群晖接口替身测试。通知使用模拟订阅和投递，设备登记与偏好写入本地测试库。请勿将单个脚本直接连到已有网站。

在 GitHub Actions 手动运行 Docker 工作流也会运行以上两套浏览器测试。版本标签的发布触发方式保持原样。

## 装扮与私有素材

- `bash tests/mobile/run.sh skins stickers` 在隔离站点检查账号切换、版本回退、私有图片权限、表情挑选和历史信件。皮肤测试需要 `zip` 命令。表情默认用合成图。
- 只有在自己的设备上核验四张专属样图时，才设置 `OURSTORY_TEST_STICKER_PACK` 为仓库外的绝对文件路径。关闭截图输出，避免个人图像进入 CI 或共享报告。

## 单独复现

```sh
bash tests/mobile/run.sh navigation nav-sync editor moment-week
bash tests/mobile/run.sh collections tree calendar together
bash tests/mobile/run.sh games
OURSTORY_TEST_ENGINE=webkit bash tests/mobile/run.sh games
bash tests/mobile/run.sh pacts pact-care couple
bash tests/mobile/run.sh checklist checklist-plans plans home agenda letters
bash tests/mobile/run.sh photos upload privacy account
bash tests/mobile/run.sh interactions notifications fallback
mkdir -p artifacts/mobile
OURSTORY_TEST_SHOTS="$PWD/artifacts/mobile" npm test --prefix tests/mobile
```

另有单独的短视频测试。安装 FFmpeg 并完成 Release 构建后运行 `node tests/mobile/story-videos.cjs`。它使用两个随机回环端口、模拟 DSM、Chromium 和临时生成的无声 WebM，检查故事集工具栏直达选片、返回定位、群晖关闭时隐藏入口、播放、拖动、忽略 Range 的情况、访客隔离和撤回。未覆盖真实 NAS 与各设备的原片解码。

| 组别 | 主要断言 |
| --- | --- |
| collections | 电脑回忆页的故事集与爱情树入口、旅行预览与去重、挑选页补记后返回、日记和清单双向关联、跨账号精选、纪念册打印、并发冲突、撤回与访客隔离 |
| tree | 手机「回忆 → 更多视图」中的故事集与爱情树入口、浇水、花果跳转、按月回看、双人日历、按内容筛选与清单撤销 |
| calendar | 双人日历主入口与旧地址、跨月、待确认和改期、分工和纪念日预填、闰日补记、日记筛选往返、访客隔离 |
| together | 打卡、补记与暂停、共同目标、周末三选与揭晓、约会、清单和情侣券 |
| checklist-plans | 清单心愿转旅行计划、两人同时创建去重、双向跳转、准备事项与心愿分开完成、关联已有计划与解除关联、访客隔离 |
| plans | 一起计划的周末默契入口，旅行、备考、备婚和自定义模板，每年独立计划与历史回看、补记纪念日、日期留空与改期、跨账号分工与完成、不同计划的事项隔离、归档与恢复、公开站点的访客隔离 |
| moment-week | 随手记与完整日记切换、副本恢复、纯图补记、周历与统一月历切换、闰日、相册带年份查找与返回、组合检索、天气与标签展示、访客权限 |
| checklist | 两人共同编辑、排序、完成日期与照片、冲突保护、访客隔离、回收恢复、批量粘贴、灵感去重、搜索与分页 |
| agenda | 首页动态日期、日历按日跳转、固定入口与混合提醒、两人分工排序、昨日故事、过期待改期、前台更新、访客隔离 |
| letters | 逐封拆信、跨页定位、私人晚点回、回信预填和寄出后的标记清理 |
| home | 首页常用入口与清空、两人首次入住、首页新信提醒与正文隐私、单次倒数、备婚分工与改期、双人选择、纸条回复、网络异常保留输入、封存权限、到期寄信和撤回、家庭相册双人确认与撤销 |
| diaries | 草稿、同日配对与解除、原作者权限、全文搜索、冲突另存、回收恢复、照片注解和年度纪念册权限 |
| couple | 手写话题、双方揭晓、免费赠送、约期与改期、完成后的日记入口、转私密与收回 |
| care | 花信日期默认共享、双人日历自动显示、私密记录和每日补充、仅分享照顾、回应、纠错、撤回、首页状态与模型分别同意。检查手机和桌面的字号、表单、弹窗和日历深浅配色 |
| navigation | 登录过滤参数、访客开放的双人确认、11 个宽度的导航、手机和桌面的三组 11 项、公约与清单的相对位置、站点描述与首页标题同步、设置与管理、自定义入口、逐项访问与高亮、情侣券同页定位、回忆视图返回、后台分组、首页固定入口、横屏、焦点和返回、配色、切换账号保留输入。Chromium 额外验证 Service Worker 断网重试和通知提示 |
| nav-sync | 同一账号跨浏览器同步、另一账号隔离、旧常用项迁移与清空、桌面顶栏自选与排序、恢复默认、日历和情侣券高亮、窄屏布局、断网重试、防伪令牌和版本冲突 |
| editor | 日历补写、预览乱序、图片数、私人副本丢包核对、两窗口冲突、提交回执、无脚本发布和撤回 |
| photos | 六视图、地图交互及底图失败、30 张上限、收起与重开、上传队列、插图与封面、留言、原图失败与省流量模式 |
| upload | 临时站点绑定回环地址上的模拟群晖，刷新、保存与清除默认相册，核对 PNG 截图的原始字节、相册回读、防重、相册共享后重选和仅选群晖封面发布随手记 |
| privacy | 双方同名时核对首页、日历、列表和详情的署名，覆盖长昵称、无头像和头像加载失败。同一篇日记混排旧附件与群晖照片。私密站点、允许访客、单篇锁、解锁与撤回。访客直接请求三种规格始终被拒绝 |
| weather | 用临时 Ed25519 密钥与浏览器内模拟实况验证和风天气 JWT 配置、无效主机与私钥拦截、凭证更换与清除、部署回退、数据来源、两人偏好、临时定位、改期、草稿、夜间雨雪和减少动态。实际 API 权限与设备定位须另行验证。 |
| account | 两账号各两台设备的昵称与登录名、旧站点设置防覆盖、拒绝重名及错误口令、会话失效、口令修改 |
| interactions | 站点修改保护、首页两人位置互换与心动计数归属、手动备份、切历法、花信输入、同题重试、兑换与履约、氛围组多表单 |
| notifications | 模拟推送点击、目标已打开、无法新开窗口、订阅开关、详情选择与退订 |
| fallback | 关闭三项布局开关，保留普通导航与明确草稿意图，覆盖有脚本与无脚本 |

## 性能

```sh
scripts/mobile-memory-baseline.sh
npm run performance --prefix tests/mobile
```

第一项用内存 SQLite 跑三组样本，对比去重结果、关联日记、查询次数、分配量与进程内存。第二项分别启动 0、100、1,000 篇日记的测试站，照片引用数为 0、800、10,000。Chromium 以 390 × 844 视口模拟 10 Mbps 下行、2 Mbps 上行、100 ms 延迟。首页和日记列表分别冷、热访问各 10 次。冷访问清空浏览器 HTTP 缓存，服务端仍在运行。每行 JSON 列出原始测量与第 75 百分位，时间单位为毫秒。图片替身直接在浏览器返回，结果无法衡量真实群晖带宽。菜单反馈按点击后两帧估算，不能代替真机输入延迟测量。

## 发布前还需单独验证

- iPhone Safari、主屏幕独立窗口、Android Chrome 与常用输入法。核对中文组合输入、键盘收起、系统返回、旋转、锁屏与唤醒。尝试放大文字、读屏和减少动态效果。
- 两个独立测试账号各自绑定群晖。使用无敏感信息的照片核对个人、自建、受邀相册，检查 20 MB 边界、断网与索引延迟、暂停与恢复、原图权限变化和位置撤回。
- 在隔离设备验证系统通知的授权、拒绝、退订及锁屏内容。打开通知期间编辑页应保留输入。确认设备上显示详情的选择，尤其是共用设备。
- 从隔离备份副本恢复并启动，核对正式记录、私人副本、旧附件、地图与设备偏好。升级前保留原镜像、卷和独立备份。
