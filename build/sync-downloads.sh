#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -lt 3 ]; then
  echo "Usage: $0 <stable|beta|preview> <source-repo> <version> [version...]" >&2
  exit 2
fi

CHANNEL="$1"
SOURCE_REPOSITORY="$2"
shift 2

: "${GH_TOKEN:?GH_TOKEN is required to download source release assets}"
: "${DOWNLOADS_TOKEN:?DOWNLOADS_TOKEN is required to push the downloads repository}"

case "$CHANNEL" in
  stable) CHANNEL_DIR="Release" ;;
  beta) CHANNEL_DIR="Beta" ;;
  preview) CHANNEL_DIR="Preview" ;;
  *) echo "Invalid release channel: $CHANNEL" >&2; exit 2 ;;
esac

DOWNLOAD_REPOSITORY="${DOWNLOAD_REPOSITORY:-InkCanvasForClass/downloads}"
mapfile -t REQUESTED_VERSIONS < <(
  printf '%s\n' "$@" |
    sed 's/^[[:space:]]*//;s/[[:space:]]*$//' |
    sed '/^$/d' |
    sort -V
)

if [ "${#REQUESTED_VERSIONS[@]}" -eq 0 ]; then
  echo "No versions were provided." >&2
  exit 2
fi

WORK_ROOT="$(mktemp -d)"
trap 'rm -rf "$WORK_ROOT"' EXIT
REPO_DIR="$WORK_ROOT/downloads"
AUTH_URL="https://x-access-token:${DOWNLOADS_TOKEN}@github.com/${DOWNLOAD_REPOSITORY}.git"

git clone --depth 1 --filter=blob:none --no-checkout "$AUTH_URL" "$REPO_DIR"
cd "$REPO_DIR"
git config user.name "github-actions[bot]"
git config user.email "41898282+github-actions[bot]@users.noreply.github.com"
git read-tree HEAD

POINTER_PATH="$CHANNEL_DIR/AutomaticUpdateVersionControl.txt"

for VERSION in "${REQUESTED_VERSIONS[@]}"; do
  STAGE_DIR="$WORK_ROOT/stage-${VERSION//\//_}"
  mkdir -p "$STAGE_DIR"

  GH_TOKEN="$GH_TOKEN" gh release download "$VERSION" \
    --repo "$SOURCE_REPOSITORY" \
    --pattern "InkCanvasForClass.CE.${VERSION}*.zip" \
    --dir "$STAGE_DIR" \
    --clobber

  mapfile -t FILES < <(find "$STAGE_DIR" -maxdepth 1 -type f -name '*.zip' -print | sort)
  if [ "${#FILES[@]}" -eq 0 ]; then
    echo "No ZIP assets found for $SOURCE_REPOSITORY@$VERSION" >&2
    exit 1
  fi

  for FILE in "${FILES[@]}"; do
    NAME="$(basename "$FILE")"
    BLOB="$(git hash-object -w "$FILE")"
    git update-index --add --cacheinfo 100644 "$BLOB" "$CHANNEL_DIR/$NAME"
  done

  CURRENT_VERSION="$(
    git show "HEAD:$POINTER_PATH" 2>/dev/null |
      tr -d '[:space:]' |
      sed 's/^[vV]//' || true
  )"
  SHOULD_UPDATE_POINTER=1
  if [ -n "$CURRENT_VERSION" ] &&
    [ "$(printf '%s\n%s\n' "$CURRENT_VERSION" "$VERSION" | sort -V | tail -n 1)" = "$CURRENT_VERSION" ] &&
    [ "$CURRENT_VERSION" != "$VERSION" ]; then
    SHOULD_UPDATE_POINTER=0
  fi

  if [ "$SHOULD_UPDATE_POINTER" -eq 1 ]; then
    POINTER_BLOB="$(printf '%s' "$VERSION" | git hash-object -w --stdin)"
    git update-index --add --cacheinfo 100644 "$POINTER_BLOB" "$POINTER_PATH"
  fi

  if git diff-index --cached --quiet HEAD --; then
    echo "Downloads mirror is already current for $VERSION."
    continue
  fi

  TREE="$(git write-tree)"
  COMMIT="$(
    printf 'Add %s %s\n' "$VERSION" "$CHANNEL" |
      git commit-tree "$TREE" -p HEAD
  )"
  git update-ref refs/heads/main "$COMMIT"
  git push origin main
  echo "Synced $SOURCE_REPOSITORY@$VERSION to $DOWNLOAD_REPOSITORY:$CHANNEL_DIR"
done
