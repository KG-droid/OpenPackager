#!/bin/sh
# Builds ScriptHost.dll, which is checked in because Visual Studio's C++ tools are not needed for anything else here.
# Needs MinGW-w64 (Debian and Ubuntu: gcc-mingw-w64-i686).
cd "$(dirname "$0")" && i686-w64-mingw32-gcc -shared -Os -s -Wall -Wextra -D_WIN32_WINNT=0x0601 -nostartfiles -nodefaultlibs -Wl,--kill-at,--no-insert-timestamp,--dynamicbase,--nxcompat,-e,_DllMain@12 \
  -o ScriptHost.dll ScriptHost.c -lmsi -lkernel32 -luser32
