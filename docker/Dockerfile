# 使用 BuildKit 内置前端，基础镜像从 mcr.microsoft.com 获取。

# ---- 构建 ---------------------------------------------------------------
# SDK 在构建机原生运行，按目标架构还原并发布。避免在 QEMU 下运行 .NET SDK。
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src

# 先只拷贝工程描述文件，依赖没变时这一层能命中缓存
COPY global.json NuGet.Config Directory.Build.props ./
COPY src/OurStory.Core/OurStory.Core.csproj      src/OurStory.Core/
COPY src/OurStory.Data/OurStory.Data.csproj      src/OurStory.Data/
COPY src/OurStory.Services/OurStory.Services.csproj src/OurStory.Services/
COPY src/OurStory.Web/OurStory.Web.csproj        src/OurStory.Web/
# 只打包目标架构需要的 SQLite 和 SkiaSharp 原生库。
RUN dotnet restore src/OurStory.Web/OurStory.Web.csproj --arch "$TARGETARCH"

COPY src/ src/
RUN dotnet publish src/OurStory.Web/OurStory.Web.csproj -c Release -o /app --arch "$TARGETARCH" --no-self-contained --no-restore

# ---- 运行 ---------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0

# tzdata：站点时区靠它解析，缺了它 Asia/Shanghai 会静默退回 UTC，
#         「今天」和「相恋第 N 天」就会差上几个小时
# curl：  healthcheck 要用，镜像里默认连 wget 都没有
RUN apt-get update \
    && apt-get install -y --no-install-recommends tzdata curl \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build /app ./
COPY LICENSE ./

# 数据库、附件、数据保护密钥和站点配置都在 /data 里，只要挂住这一个目录就不会丢东西。
# 先在镜像里建好并交给 app 用户，命名卷初始化时会带上这份属主。
RUN mkdir -p /data /backups && chown -R app:app /data /backups
USER app
VOLUME ["/data", "/backups"]

# 镜像里只留运行参数：端口和数据目录。站点怎么配，看 /data/ourstory.json
ENV ASPNETCORE_HTTP_PORTS=8080 \
    OURSTORY_DATA_DIR=/data \
    OURSTORY_BACKUP_DIR=/backups \
    DOTNET_gcServer=0

EXPOSE 8080
ENTRYPOINT ["dotnet", "OurStory.Web.dll"]
