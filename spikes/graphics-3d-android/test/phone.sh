# Shared by the tests. ADB may name a command that already chooses the phone, ADB_SERIAL picks one of several.
# Where a phone is shared, PHONE_LOCK is a folder that exists while somebody uses it.
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd); APP=dev.gameengine.proof3d; OUT=${OUT:-$HERE/../measured/new}; mkdir -p "$OUT"
APK=${APK:-$HERE/../bin/Release/net10.0-android/android-arm64/$APP-Signed.apk}
phone() { if [ -n "$ADB_SERIAL" ]; then ${ADB:-adb} -s "$ADB_SERIAL" "$@"; else ${ADB:-adb} "$@"; fi </dev/null; }
begin() {
  if [ -n "$PHONE_LOCK" ]; then
    mkdir "$PHONE_LOCK" 2>/dev/null || { echo "the phone is in use: $(cat "$PHONE_LOCK"/* 2>/dev/null)"; exit 3; }
    echo "3D proof agent, $(date +%H:%M), $$" > "$PHONE_LOCK/owner"
  fi
  trap finish EXIT; trap "exit 143" INT TERM
  [ "$(heat)" -lt 420 ] || { echo "too hot: $(heat)"; exit 4; }
  [ -z "$INSTALL" ] || phone install --user 0 -r "$APK" | tail -1
  phone shell am force-stop --user 0 $APP; SINCE=$(phone shell date +%s | tr -d '\r'); open; sleep 12
}
finish() {
  [ -z "$PHONE_LOCK" ] || grep -q ", $$\$" "$PHONE_LOCK/owner" 2>/dev/null || return
  phone shell am force-stop --user 0 $APP; [ -z "$PHONE_LOCK" ] || rm -rf "$PHONE_LOCK"
}
heat() { phone shell dumpsys battery | awk '/^  temperature/{print $2}' | tr -d '\r'; }
front() { phone shell dumpsys activity activities | grep -m1 topResumedActivity | grep -q $APP; }
open() { phone shell input keyevent KEYCODE_WAKEUP; phone shell am start -W --user 0 -n $APP/.MainActivity | grep Error; }
order() { phone shell am broadcast --user 0 -a proof3d.do -p $APP --es do "$1" > /dev/null; }
memory() { phone shell dumpsys meminfo $APP | awk '/TOTAL PSS/{print int($3/1024)}'; }
log() { phone logcat -d -v epoch -s 'Proof3D:*' 'AndroidRuntime:E' 'DEBUG:F' 'mono-rt:E' | awk -v s="$SINCE" '$1+0>=s' | cut -d: -f2- | cut -c1-900; }
