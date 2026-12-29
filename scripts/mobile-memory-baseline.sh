#!/bin/sh
# 临时内存数据库默认跑全套。可选在新建的空站上写样本，以浏览器拦截 /private/photos/ 提供测试图片。
# 建站时设置 OURSTORY_SYNOLOGY_URL=http://127.0.0.1:19999。不要将该环境接到真实 NAS。
# CC_MOBILE_EMPTY_SITE=/tmp/example/bench-100 scripts/mobile-memory-baseline.sh 100
set -eu
cd "$(dirname "$0")/.."
size="${1:-all}"
case "$size" in
    all) [ -z "${CC_MOBILE_EMPTY_SITE:-}" ] || { echo '写入空站时须指定样本大小。' >&2; exit 2; };;
    0|100|1000) ;;
    *) echo '样本大小只支持 0、100、1000 或 all。' >&2; exit 2;;
esac
export CC_MOBILE_LOAD="$size"
dotnet test tests/OurStory.Tests/OurStory.Tests.csproj --filter 'FullyQualifiedName~MobileMemoryBaseline' --logger 'console;verbosity=detailed' --nologo
