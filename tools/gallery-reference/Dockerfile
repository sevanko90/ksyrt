# The reference compiler and dumper for the gallery: Kaitai's GPL tools, which run here and nowhere else.
#
# Kaitai Struct's compiler (GPLv3) and kaitai-struct-visualizer, with its `ksdump` (GPLv3), are installed
# in this image to write the reference dumps the gallery agreement test compares Ksyrt with. They are never
# part of Ksyrt's build, its tests or its package: only their output - JSON, data - is committed. See
# make-references.sh, which is what runs in the container.
#
#   docker build -t ksyrt-gallery-reference tools/gallery-reference
#   docker run --rm -v "$PWD:/work" ksyrt-gallery-reference
#
# The versions used are written beside each reference (Ksyrt.Tests/Gallery/reference/VERSIONS.txt).
FROM ruby:3.3-bookworm@sha256:e2bd2e75c5543d79ce392526f3b53ebae08d7004449771fac54d4303ab1ec22d

ARG KAITAI_COMPILER_VERSION=0.11
ARG VISUALIZER_VERSION=0.11
ARG KAITAI_RUNTIME_VERSION=0.11

RUN apt-get update \
 && apt-get install -y --no-install-recommends ca-certificates curl default-jre-headless python3 \
 && rm -rf /var/lib/apt/lists/*

# The compiler's release package; its .deb brings its own launcher, `kaitai-struct-compiler`.
RUN curl -fsSL -o /tmp/ksc.deb \
      "https://github.com/kaitai-io/kaitai_struct_compiler/releases/download/${KAITAI_COMPILER_VERSION}/kaitai-struct-compiler_${KAITAI_COMPILER_VERSION}_all.deb" \
 && apt-get update && apt-get install -y /tmp/ksc.deb && rm -rf /tmp/ksc.deb /var/lib/apt/lists/*

# ksdump comes with the visualizer gem, and needs the Ruby runtime for the formats it compiles.
RUN gem install kaitai-struct-visualizer -v "${VISUALIZER_VERSION}" --no-document \
 && gem install kaitai-struct -v "${KAITAI_RUNTIME_VERSION}" --no-document

WORKDIR /work
COPY make-references.sh /usr/local/bin/make-references.sh
RUN chmod +x /usr/local/bin/make-references.sh
ENTRYPOINT ["/usr/local/bin/make-references.sh"]
