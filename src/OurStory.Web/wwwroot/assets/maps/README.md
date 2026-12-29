# 离线回忆地图

Made with Natural Earth. 底图数据来自 [Natural Earth](https://www.naturalearthdata.com/about/terms-of-use/)，原始矢量数据属于公共领域。网站直接读取项目内的 `earth.json`，不向地图提供商请求瓦片或查询地点。该文件只含基础地理数据，没有用户照片、轨迹或地点。

| 数据层 | 来源 | 压缩包版本 |
| --- | --- | --- |
| land | [1:50m 陆地](https://www.naturalearthdata.com/downloads/50m-physical-vectors/50m-land/) | 4.1.0 |
| water | [1:50m 湖泊与水库](https://www.naturalearthdata.com/downloads/50m-physical-vectors/50m-lakes-reservoirs/) | 5.0.0 |
| rivers | [1:50m 河流与湖泊中心线](https://www.naturalearthdata.com/downloads/50m-physical-vectors/50m-rivers-lake-centerlines/) | 5.0.0 |
| cities | [1:10m 城镇点](https://www.naturalearthdata.com/downloads/10m-cultural-vectors/10m-populated-places/) | 5.1.2 |

轮廓经简化，保留东亚较多细节。地理图层只使用自然地貌和部分中文城市名，不含行政区划。图示适合回顾旅行，无法提供街道或导航精度。

## 文件格式

- 陆地、湖泊和河流使用 SVG 路径数据。每个子路径由一个绝对起点、相对线段和可选闭合标记构成。水平、垂直坐标为经度、纬度的百分之一度整数，北向为正。
- 城市按标注优先级、经度整数、纬度整数、中文名的顺序组成数组。保留全球 scalerank 不超过 4 的记录，并补充东经 72 至 138 度、北纬 14 至 55 度内的更多城镇。
- 浏览器使用等距圆柱投影，基准纬度约为北纬 35 度。地点标记与地理图层共用同一坐标变换。
