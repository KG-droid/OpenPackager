#!/bin/sh
# Builds ScriptHost.dll, Warning.dll, Recorder.dll, Links.dll, Setup.exe, Closing.exe and the two ComReader programs, which are checked in because Visual Studio's C++ tools are not needed for anything else here.
# Needs MinGW-w64 (Debian and Ubuntu: gcc-mingw-w64-i686 and gcc-mingw-w64-x86-64).
set -e
cd "$(dirname "$0")"
i686-w64-mingw32-gcc -shared -Os -s -Wall -Wextra -D_WIN32_WINNT=0x0601 -nostartfiles -nodefaultlibs -Wl,--kill-at,--no-insert-timestamp,--dynamicbase,--nxcompat,-e,_DllMain@12 \
  -o ScriptHost.dll ScriptHost.c -lmsi -lkernel32 -luser32
# Inlined, the buffers together need a stack check that comes with the C runtime.
i686-w64-mingw32-gcc -shared -fno-inline -Os -s -Wall -Wextra -D_WIN32_WINNT=0x0601 -nostartfiles -nodefaultlibs -Wl,--kill-at,--no-insert-timestamp,--dynamicbase,--nxcompat,-e,_DllMain@12 \
  -o Warning.dll Warning.c -lmsi -lsetupapi -ladvapi32 -lkernel32 -luser32
i686-w64-mingw32-gcc -shared -fno-inline -Os -s -Wall -Wextra -D_WIN32_WINNT=0x0601 -nostartfiles -nodefaultlibs -Wl,--kill-at,--no-insert-timestamp,--dynamicbase,--nxcompat,-e,_DllMain@12 \
  -o Recorder.dll Recorder.c -lmsi -lkernel32 -luser32
i686-w64-mingw32-gcc -shared -fno-inline -Os -s -Wall -Wextra -D_WIN32_WINNT=0x0601 -nostartfiles -nodefaultlibs -Wl,--kill-at,--no-insert-timestamp,--dynamicbase,--nxcompat,-e,_DllMain@12 \
  -o Links.dll Links.c -lmsi -lkernel32 -luser32
i686-w64-mingw32-windres Setup.rc -O coff -o Setup.res.o
i686-w64-mingw32-gcc -municode -mwindows -static-libgcc -Os -s -Wall -Wextra -D_WIN32_WINNT=0x0601 -Wl,--no-insert-timestamp,--dynamicbase,--nxcompat \
  -o Setup.exe Setup.c Setup.res.o -lcomctl32 -lshell32 -ladvapi32 -lgdi32
i686-w64-mingw32-windres Closing.rc -O coff -o Closing.res.o
i686-w64-mingw32-gcc -municode -mwindows -static-libgcc -Os -s -Wall -Wextra -D_WIN32_WINNT=0x0601 -Wl,--no-insert-timestamp,--dynamicbase,--nxcompat \
  -o Closing.exe Closing.c Closing.res.o -lcomctl32 -lshell32 -ladvapi32 -lwtsapi32 -lversion -lole32
rm Setup.res.o Closing.res.o
# A library only loads into a program of its own bitness.
for target in i686:x86 x86_64:x64; do
  "${target%:*}"-w64-mingw32-gcc -municode -mwindows -static-libgcc -Os -s -Wall -Wextra -D_WIN32_WINNT=0x0601 -Wl,--no-insert-timestamp,--dynamicbase,--nxcompat \
    -o "ComReader-${target#*:}.exe" ComReader.c -lole32 -loleaut32 -luuid -ladvapi32
done
