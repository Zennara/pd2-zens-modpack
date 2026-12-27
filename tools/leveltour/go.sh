#!/bin/bash
# go.sh <copies> <seconds>: runs whatever probe is installed in N muted, low-priority test copies.
# Closes every test copy at once if the real game's process goes away, so it can always be started again.
G=E:/Odin/pd2-test; D=E:/Odin/scratch/payday2/leveltour; PV=C:/Users/Keagan/Documents/GitHub/pd2-void-ui-hotline/tools/preview
allow() { powershell -NoProfile -Command '$h=$null; if([Threading.EventWaitHandle]::TryOpenExisting("Local\Diesel Engine Game raid",[ref]$h)){[void]$h.Set()}'; }
export SteamAppId=218620 SteamGameId=218620; end=$(( $(date +%s) + $2 )); C="$LOCALAPPDATA/PAYDAY 2/crash.txt"; S=$D/stop; rm -f $S
R=$(powershell -NoProfile -Command "(Get-CimInstance Win32_Process -Filter \"Name='PAYDAY2.exe'\" | ? {\$_.ExecutablePath -like 'C:*'}).ProcessId" | tr -dc 0-9); echo "real game pid ${R:-none}"
real_ok() { [ -z "$R" ] || tasklist //FI "PID eq $R" 2>/dev/null | grep -qi PAYDAY2; }
one() { cd $G; for r in 1 2 3 4; do [ -f $S ] && return
  allow; ./PAYDAY2.exe >/dev/null 2>&1 & B=$!; sleep 1; P=$(cat /proc/$B/winpid); echo "$1.$r pid $P $(date +%T)"
  (sleep 10; allow) & powershell -NoProfile -ExecutionPolicy Bypass -File $PV/mute.ps1 $P >/dev/null 2>&1 &
  (sleep 4; powershell -NoProfile -Command "(Get-Process -Id $P).PriorityClass='BelowNormal'") >/dev/null 2>&1 &
  while kill -0 $B 2>/dev/null; do sleep 1; real_ok || { touch $S; echo "REAL GAME GONE"; }; [ $(date +%s) -gt $end ] && { touch $S; echo TIMEOUT; }; [ -f $S ] && { taskkill //F //PID $P >/dev/null 2>&1; return; }; done
  wait $B; x=$?; echo "$1.$r exit $x $(date +%T)"; { [ $x = 0 ] || [ -f $D/finished ]; } && return; cp "$C" $D/crash-$1.$r.txt; sleep 2; done; }
for i in $(seq $1); do one $i & [ $i -lt $1 ] && sleep 20; done; wait %1 2>/dev/null; wait
