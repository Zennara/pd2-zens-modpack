# Level tour

Loads a list of levels one after another in the test copy with bots on and records crashes, movement and frame times.

1. In `E:/Odin/scratch/payday2/leveltour`, make `tour/out` and `tour/claim`, and put level ids in `tour/list.txt`, one per line.
   Plain id: raises the alarm, 18 s. Id with `+s`: stays in stealth for 60 s and counts guards.
2. Back up `E:/Odin/pd2-test/mods/ZenProbe`, then copy the `.lua` files and `mod.txt` over it.
3. Run `bash go.sh <copies> <seconds>`. Results land in `tour/out/<level>.iter`, or `.base` without Iter installed.
4. Restore the ZenProbe backup.

It closes the test copies as soon as the real game's process ends, so the real game can be started again.
Exit code 139 after the last level is only the forced exit.
