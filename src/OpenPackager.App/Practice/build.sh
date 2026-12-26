#!/bin/sh
# Builds Practice.exe, which is checked in. Needs MinGW-w64 (Debian and Ubuntu: gcc-mingw-w64-i686).
set -e
cd "$(dirname "$0")"
i686-w64-mingw32-windres Practice.rc -O coff -o Practice.res.o
i686-w64-mingw32-gcc -municode -mwindows -Os -s -Wall -Wextra -Wl,--no-insert-timestamp,--dynamicbase,--nxcompat -o Practice.exe Practice.c Practice.res.o
rm Practice.res.o
