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

## 单独复现

```sh
bash tests/mobile/run.sh navigation editor
bash tests/mobile/run.sh photos privacy account
bash tests/mobile/run.sh interactions notifications fallback
mkdir -p artifacts/mobile
OURSTORY_TEST_SHOTS="$PWD/artifacts/mobile" npm test --prefix tests/mobile
```

| 组别 | 主要断言 |
| --- | --- |
| navigation | 登录过滤参数、11 个宽度的导航、横屏、焦点和返回、配色、切换账号保留输入。Chromium 额外验证 Service Worker 断网重试和通知提示 |
| editor | 日历补写、预览乱序、图片数、私人副本丢包核对、两窗口冲突、提交回执、无脚本发布和撤回 |
| photos | 六视图、地图交互及底图失败、30 张上限、收起与重开、上传队列、插图与封面、留言、原图失败与省流量模式 |
| privacy | 双方同名时核对首页、日历、列表和详情的署名，覆盖长昵称、无头像和头像加载失败。同一篇日记混排旧附件与群晖照片。私密站点、允许访客、单篇锁、解锁与撤回。访客直接请求三种规格始终被拒绝 |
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
