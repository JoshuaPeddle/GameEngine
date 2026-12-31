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
  # WHILE_INSTALLING may name a command that answers a question the phone asks during an installation.
  if [ -n "$INSTALL" ]; then { [ -z "$WHILE_INSTALLING" ] || { sleep 7; $WHILE_INSTALLING; } > /dev/null 2>&1; } & phone uninstall --user 0 $APP > /dev/null; phone install --user 0 "$APK" | tail -1 | grep -E "Success|complete" || { echo "the app was not installed"; exit 7; }; wait $!; fi
  phone shell am force-stop --user 0 $APP; SINCE=$(phone shell date +%s | tr -d '\r')
  # Kept from the start on this side: the phone's own buffer is short and forgets the beginning of a long test.
  KEPT=$(mktemp); phone logcat -v epoch -s 'Proof3D:*' 'AndroidRuntime:E' 'DEBUG:F' 'mono-rt:E' > "$KEPT" 2> /dev/null & KEEPER=$!
  open; sleep 12
  # An older app left on the phone would answer just as well, so the log has to name the build that was compiled last.
  built=$(python3 "$HERE/build.py" "$HERE/../obj/Release/net10.0-android/android-arm64/Proof3D.dll"); running=$(log | sed -n 's/.*BUILD \([0-9a-f]*\).*/\1/p' | tail -1)
  [ "$built" = "$running" ] || { echo "the phone runs build '$running', not '$built'"; [ -n "$ANY_BUILD" ] || exit 8; }
}
finish() {
  [ -z "$KEEPER" ] || kill "$KEEPER" 2> /dev/null; rm -f "$KEPT"
  [ -z "$PHONE_LOCK" ] || grep -q ", $$\$" "$PHONE_LOCK/owner" 2>/dev/null || return
  phone shell am force-stop --user 0 $APP; [ -z "$PHONE_LOCK" ] || rm -rf "$PHONE_LOCK"
}
heat() { phone shell dumpsys battery | awk '/^  temperature/{print $2}' | tr -d '\r'; }
saving() { phone shell settings get global low_power | tr -d '\r'; }
front() { phone shell dumpsys activity activities | grep -m1 topResumedActivity | grep -q $APP; }
open() { phone shell input keyevent KEYCODE_WAKEUP; phone shell am start -W --user 0 -n $APP/.MainActivity | grep Error; }
order() { phone shell am broadcast --user 0 -a proof3d.do -p $APP --es do "$1" > /dev/null; }
memory() { phone shell dumpsys meminfo $APP | awk '/TOTAL PSS/{print int($3/1024)}'; }
log() { sleep 1; tr -d '\r' < "$KEPT" | awk -v s="$SINCE" '$1+0>=s' | cut -d: -f2- | cut -c1-900; }
charge() { phone shell dumpsys battery | tr -d '\r' | awk '/^  Charge counter/{print $3}'; }
charger() { phone shell dumpsys battery | grep -c "powered: true"; }
# late LABEL SECONDS: counts late pictures by the app and by Android's compositor, appended to $L
late() {
  front || { echo "the app is not in front" | tee -a "$L"; exit 5; }
  [ "$(heat)" -lt 420 ] || { echo "too hot: $(heat)" | tee -a "$L"; exit 4; }
  sleep 4; phone shell dumpsys SurfaceFlinger --timestats -clear > /dev/null; order zero; sleep "$2"; order count; sleep 1
  { echo "== $1, battery $(heat) tenths C, power saving $(saving)"; log | grep TOTAL | tail -1; log | grep STEPS | tail -1; phone shell dumpsys SurfaceFlinger --timestats -dump | python3 "$HERE/shown.py"; } | tee -a "$L" | grep -E "^==|TOTAL|screen:" | cut -c1-230
}
