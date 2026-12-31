# CC Our Story 皮肤文件编写指南

仅适用于皮肤制作、导入器开发和发布审核。新建全站皮肤选 `ccskin` v2，保留对 v1 轻装饰包的兼容。在「后台 → 管理 → 皮肤管理」 (`/admin/skins`) 导入并安装。在「更多 → 设置与管理 → 节日装扮」 (`/appearance`) 试穿、固定或绑定节日。默认按站点当天的节日换装，两人的偏好分别保存。

## 最快做出一套私人皮肤

1. 在仓库外新建一个空文件夹，复制下方南瓜示例的 JSON 为 `manifest.json`。改成自己的英文 `key` 和显示名。初次版本用 `1`。
2. 放入自己有权使用的透明图。只有一张图时，保留 `"art": { "hero": "hero.webp" }`，删除清单中其余图片字段。若只有一张图片并想沿用内置配色，也可直接上传静态图片，免写清单。
3. 按下方的配色说明设置日间与夜间颜色，用文末的命令打包，命令中去掉没有引用的文件。选择文件后先确认本机预览，点击「确认安装」后由服务器进行完整校验。
4. 在节日装扮页点击「试穿」查看实际首页。试穿不保存。要检查其他页面，选中该皮肤、保存装扮，切换日历和信箱。检查后可恢复「跟随节日」。
5. 更新时沿用同一 `key`，`version` 大于保留的所有版本。后台保留当前版和另一版，支持切换、停用、撤销共享和卸载。每个导入账号的皮肤总额度为 128 MiB，旧版也计入。

## 私有素材优先隔离

- 为个人或两人制作的皮肤，在 Git 工作树和 Docker 构建上下文之外创建工作目录。原始图片、皮肤包、缩略图、设计源文件和含私人图案的截屏都留在私有环境。文件名与清单也可能透露素材内容。
- 需要保密或没有明确公开分发授权的资源，通过自托管实例的后台导入。不要放入 `src/`、`wwwroot/`、仓库测试夹具、远端图床、镜像、Release、构建缓存、公开文档、PR 附件或 CI 截图。不要为了演示而上传素材或调用外部转换服务。
- 公共代码只需认识包格式、可用槽位和通用节日 ID。测试使用自行生成的几何占位图或确定可以公开的素材。皮肤包中不要夹带照片原件、专属表情、真实账号标识、位置、密钥或实例配置。
- 皮肤仅描述外观。日期判定、调休、可见范围、角色筛选、天气、动效、导航与数据读取由应用负责。安装、共享与启用是三个独立动作。默认仅导入者可选，不替另一账号换装。

## v2 全站皮肤

在仓库外建立素材目录。清单文件 `manifest.json` 与图片放在同一层，文件名区分大小写。清单使用 UTF-8 无 BOM 的标准 JSON 对象，双引号，无注释、尾逗号或重复键。

### 示例 · 南瓜小夜灯

```text
pumpkin.ccskin.zip
├── manifest.json
├── hero.webp
├── calendar.webp
├── boy.webp
├── girl.webp
└── corner.webp
```

```json
{
  "format": "ccskin",
  "schema": 2,
  "key": "pumpkin",
  "version": 1,
  "name": "南瓜小夜灯",
  "suggestedFestivals": [
    "halloween"
  ],
  "light": {
    "paper": "#FBF2E9",
    "surface": "#FFFCF8",
    "ink": "#392442",
    "muted": "#74536A",
    "line": "#E7CFCA",
    "nav": "#FFF8EF",
    "accent": "#663777",
    "wash": "#F8DECE",
    "primary": "#A4430B",
    "onPrimary": "#FFFFFF",
    "ring": "#EE8C36"
  },
  "dark": {
    "paper": "#21172F",
    "surface": "#30203D",
    "ink": "#FFF0DE",
    "muted": "#D8BDD8",
    "line": "#59405C",
    "nav": "#291C36",
    "accent": "#FFC08B",
    "wash": "#4C304D",
    "primary": "#FFA95A",
    "onPrimary": "#3A1430",
    "ring": "#FFAA53"
  },
  "art": {
    "hero": "hero.webp",
    "calendar": "calendar.webp",
    "avatarBoy": "boy.webp",
    "avatarGirl": "girl.webp",
    "corner": "corner.webp"
  },
  "pattern": "stars",
  "mirrorPinsOnSwap": false,
  "pinsOnTop": false,
  "reaction": "stars"
}
```

### 配色

`light` 与 `dark` 各自必须提供以下 11 个色值。仅接受六位十六进制 RGB `#RRGGBB`，字母大小写不限。两组均独立测试，不自动反转颜色。

| 字段 | 作用 |
| --- | --- |
| `paper`、`surface` | 页面底色、卡片与弹层底色 |
| `ink`、`muted` | 正文与标题、次要说明和时间 |
| `line`、`nav` | 分隔与边线、桌面导航与移动底栏底色 |
| `accent`、`wash` | 链接与选中强调色、选中项与节日卡浅底 |
| `primary`、`onPrimary` | 主按钮底色及其文字和图标，成对使用 |
| `ring` | 头像外环，勿挪作键盘焦点色 |

配对对比度须达到 4.5∶1。系统检查 `ink` 和 `muted` 相对 `paper`、`surface`，`muted` 相对 `nav`，`accent` 相对 `paper`、`surface`、`wash`，以及 `primary` 与 `onPrimary`。两套色板都要通过。请在实机上额外检查半透明区域、插画叠放和小字。

### 透明图与装饰

**所有内置皮肤统一采用手绘风格。** 新增、重绘和补图都遵循同一套要求，制作私有皮肤时也默认沿用。已有导入包保持原样，导入器不限制画风。

- 用带自然起伏的彩铅线条勾勒轮廓，配低饱和淡水彩、少量排线和留白。纸纹只出现在着色区域，透明边缘保持干净。避免 3D 渲染、写实毛发、金属高光、塑料质感和厚重投影。
- 同一套的首页插画、两枚头像挂件、日历与卡片角饰保持线条、用色和笔触一致。大图表现节日场景，小图用简洁、各有区别的轮廓。不要画文字、水印、白色贴纸边或整块底板。
- 在真实尺寸下查看浅色与深色界面。缩小后应能认出主题，挂件避开人脸，插图不压住标题，正文和日记内容始终清晰可读。

| 字段 | 制作要求 |
| --- | --- |
| `art.hero` | 必填。首页装饰图，等比完整显示。可从 768 × 512 像素或正方形透明图开始 |
| `art.calendar` | 可选。日历角饰，建议 320 × 320 像素。省略时复用 `hero` |
| `art.avatarBoy`、`art.avatarGirl` | 分别可选。只画小南瓜等独立挂件，建议约 192 × 192 像素、透明底。禁止包含任何原始头像、头像裁片或昵称。省略哪一项，该角色就不加挂件 |
| `art.corner` | 可选。卡片角饰，建议约 320 × 320 像素。保持文字与操作区域空净，省略时不加角饰 |

多个位置可以引用同一文件，ZIP 中只放一份。若两人使用相同挂件，将两个头像字段都指向这张图。挂件跟随被展示者的角色，交换左右位置或更换查看账号不改变归属。

- `pattern` 可选，控制背景纹样。取值为 `none`、`stars`、`petals`、`hearts`、`leaves`、`snow`。雪花纹样不代表实况降雪。
- `reaction` 可选，控制点击「想你」后的短暂反馈。取值为 `none`、`stars`、`hearts`、`petals`。
- `pattern` 和 `reaction` 省略时均为 `none`。只指定应用内置效果的名字，不传动画脚本或任意样式。
- `mirrorPinsOnSwap` 是 v2 清单的可选布尔字段，默认 `false`。要让角色始终面朝对方，男生挂件原图朝右、女生挂件原图朝左，在清单顶层设置 `"mirrorPinsOnSwap": true`。至少提供一个头像挂件。首页设为「女左男右」时，站点自动水平翻转挂件，头像照片和双人插画保持原样。文字、徽标等有固定方向的挂件请省略该字段。旧版导入器会拒绝未知字段，请先更新站点。
- 帽子、耳朵等头饰可在 v2 清单顶层设置 `"pinsOnTop": true`，至少提供一个头像挂件。两侧的挂件会贴在头像上缘居中，按原比例缩放。建议用宽高比约 3∶1 的成对耳朵或约 2∶1 的单顶帽子，四周少留透明空白。可同时启用换位镜像。省略或设为 `false` 时沿用外下角位置。

### 预览三档强度

先看「仅配色」，再看「加挂件」是否避开人物脸部，最后在「完整装扮」下检查插画、纹样、卡片与点击反馈。逐档交换左右、切换深浅色并点「想你」。强度由使用者选择，包内不保存偏好。

## v1 轻装饰包

在仓库外建立一个目录。将一张静态透明 WebP 放在 `manifest.json` 旁。文件名区分大小写。ZIP 打开后直接看到这两个文件。

```text
moon-letter.ccskin.zip
├── manifest.json
└── moon.webp
```

v1 的 `light`、`dark` 各只填写 `accent` 与 `wash`，`art` 中仅有必填的 `hero` 和可选的 `calendar`。保留原包，其他颜色沿用应用默认值，缺少挂件时不会添加。升级到 v2 时补齐两套颜色，更新 `schema` 并递增 `version`。

```json
{
  "format": "ccskin",
  "schema": 1,
  "key": "moon-letter",
  "version": 1,
  "name": "桂月来信",
  "suggestedFestivals": ["mid-autumn"],
  "light": { "accent": "#945522", "wash": "#FAEBCD" },
  "dark": { "accent": "#F4C57F", "wash": "#3D302D" },
  "art": { "hero": "moon.webp", "calendar": "moon.webp" }
}
```

## 通用字段与兼容性

| 字段 | 规则 |
| --- | --- |
| `format`、`schema` | 格式固定为 `ccskin`，协议为整数 `1` 或 `2`。未知协议拒绝导入，不做部分安装 |
| `key` | 同一款皮肤的稳定标识，1–48 个字符，匹配 `^[a-z][a-z0-9-]{0,47}$`。更新时不改，另存新设计时换标识 |
| `version` | 正整数，从 1 开始。内容修改后递增，与应用版本无关。安装身份由实例、所有者和 key 共同确定 |
| `name` | 后台显示名，去首尾空白后 1–24 个 Unicode 文本元素，纯文本，不含路径、控制字符或标记语言。不要把标题画在素材上 |
| `suggestedFestivals` | 可选。节日 ID 的无重复数组，省略或空数组允许手动选择。只供管理页建议，不能自动覆盖个人选择 |

按各自协议检查字段、枚举和节日 ID。未知值需要明确报错，提示文件、字段和修正方式。包内没有 `owner`、`visibility`、`enabled`、`priority`、定位、天气接口或可执行动作。个人偏好与使用权限由站点另存。

### 节日 ID

| 公历或节气 | ID | 农历 | ID |
| --- | --- | --- | --- |
| 元旦 | `new-year` | 除夕 | `lunar-eve` |
| 情人节 | `valentine` | 春节 | `spring-festival` |
| 清明节 | `qingming` | 元宵节 | `lantern` |
| 劳动节 | `labour-day` | 端午节 | `dragon-boat` |
| 5 月 20 日 | `love-520` | 七夕 | `qixi` |
| 国庆节 | `national-day` | 中秋节 | `mid-autumn` |
| 万圣节 | `halloween` | 重阳节 | `double-ninth` |
| 平安夜 | `christmas-eve` | | |
| 圣诞节 | `christmas` | | |

同一款用于除夕、春节时填 `["lunar-eve", "spring-festival"]`。不要把某一年的公历日期写进农历节日配置。农历非闰月规则、除夕、清明和年度调休都交给日期服务。独立装扮不改变日历上的节名或「休」「班」。

## 导出图片与打包

两版均接收静态 PNG、JPG 或 WebP，扩展名为 `.png`、`.jpg`、`.webp`。先实际转码，去掉 EXIF、GPS、作者和设备信息。头像挂件使用带透明通道的 PNG 或 WebP。图案周围留少量空白，小图应在实际尺寸可辨认。表情动图使用独立的 `ccstickers` 格式。

使用平铺小写 ASCII 文件名，图片名匹配 `^[a-z0-9-]{1,48}[.](png|jpg|webp)$`。两版都采用 ZIP 存储模式（Store），不加密。只装入清单及其引用的普通文件，不包含外层目录。整包最多 6 个文件、12 MiB，单图不超过 4 MiB，单边不超过 4096 像素，每张不超过 1200 万像素，清单上限 16 KiB。

在 macOS 或 Linux 上进入私有素材目录执行。请按实际清单列出文件名，避免用通配符打入其他素材。输出文件已存在时更换名称，防止旧条目混入。

```sh
python3 -m json.tool manifest.json > /dev/null &&
test ! -e ../pumpkin.ccskin.zip &&
zip -X -0 ../pumpkin.ccskin.zip manifest.json hero.webp calendar.webp boy.webp girl.webp corner.webp &&
unzip -t ../pumpkin.ccskin.zip &&
unzip -Z1 ../pumpkin.ccskin.zip
```

v1 示例改用 `../moon-letter.ccskin.zip` 作输出名，文件列表只需 `manifest.json moon.webp`。Windows 选中文件本身，用 ZIP 存储模式打包。JSON 语法和 ZIP 校验通过后，仍需核对结构、图片和实际显示。

## 前台接入要点

- 首页置顶时，所有装扮都沿用默认首页的透明顶栏，首屏背景与手机安全区自然衔接，不加横向分割线或阴影。滚动后和进入内页时恢复导航底色。检查手机和桌面的置顶、下滑、回顶三种状态。
- 在前台 `Pages/Shared/_Layout.cshtml` 保留 `data-theme` 和本机深浅色选择，仅在已获授权时另设 `data-skin`。由应用在 `shell.css` 之后将白名单色值映射到页面、导航、按钮、卡片、日历和信箱。同步校正浏览器主题色及手机样式。后台沿用当前账号的装扮，未登录的登录页和访客页只能使用全站设置中的内置装扮。
- 日历「今天」与「选中」始终可区分。不要统一替换全局 `--pink`，以免改变重要日、花信和焦点状态。保护休班、错误、危险、禁用等语义。导入时会拒绝不符合对比度要求的配色。
- 首页头像保留 `.avatar` 的原图裁剪和文字回退，用外层定位挂件，避免被 `overflow: hidden` 裁掉。日记与时间轴按 `_StoryAuthor.cshtml` 的 `data-author` 绑定，极小头像只保留色环。装饰不占布局，不接受点击，不进入读屏内容，不能改变头像原图、裁剪记录或想你按钮的长按行为。
- 系统减少动态时保留静态外观。天气层独立控制，避免和节日效果叠加过多。皮肤失效或关闭时恢复可用的原界面。

## 导入器与验收

- 收到包先限制大小、条目数和解码预算。校验本地头与中央目录、CRC、文件签名和真实解码类型。拒绝重名、未引用文件、目录、绝对或相对路径、链接、嵌套包、隐藏文件、动态图片、SVG、JS、CSS、HTML、字体、远端 URL 与内嵌数据地址。原始图经过校验、重编码后再保存。
- 先预览再安装。相同 key、版本与内容重复导入应幂等。同一版本不同内容需升版或另存。高版本安装失败时保留原版本与原映射。禁止从包中读取账户权限、服务地址或站点偏好。
- 运行时使用私有存储与受保护端点，逐次检查当前账号和共享关系。资源响应设为 `private, no-store`，不写入 Service Worker 缓存。仅前端隐藏入口不足以隔离私有资源。撤销共享、退出、删除、切换账号和关系失效后验证旧地址不可继续取图。
- 检查浅色、深色、跟随系统，至少覆盖 320 像素手机和桌面。核对标题、长昵称、头像、想你按钮、日历角标无重叠。试验同日多节、雨雪、停用、坏图和访客访问。把站点备份恢复到隔离目录后核对图像及权限。
- 发布前查看 `git status --short`、`git diff --cached --name-only`、构建上下文与发布清单。私有图片、样包和它们的截图不得进入公开产物。若在编写皮肤时发现应用格式已更新，先核对导入器与测试，再同步更新本指南和非私有示例。

## 维护内置主题

运行中的内置清单位于 `src/OurStory.Web/Infrastructure/Skins/Festivals.json`，应用以嵌入资源加载，图片位于 `src/OurStory.Web/wwwroot/assets/season/<key>/`。这里的图片对所有人公开，只放允许公开分发的原创节日图形。私有包通过 `SkinPackage.Parse`、`SkinLibrary.Install` 写进数据库，由 `/private/skins/` 校验所有权和共享状态后读图。

改动格式时同步更新 `SkinManifest.cs`、`SkinLibrary.cs`、`SkinState.cs`、`skin-import.js`、本指南和回归测试。前台装扮用 `season.css` 和 `season.js`，登录后的共享布局负责首次渲染。

```sh
dotnet test tests/OurStory.Tests -c Release --filter FullyQualifiedName~SkinTests
bash tests/mobile/run.sh skins
OURSTORY_TEST_ENGINE=webkit bash tests/mobile/run.sh skins
```
