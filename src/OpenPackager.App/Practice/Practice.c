// The small program that the tour packages. It only shows a message, so it is safe to install and remove.
#include <windows.h>
int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, PWSTR arguments, int show)
{
    (void)instance; (void)previous; (void)arguments; (void)show;
    MessageBoxW(NULL, L"Hello! This program was installed by the package you made in the OpenPackager tour.\n\nYou can remove it in Settings, under Installed apps.", L"Practice App", MB_OK | MB_ICONINFORMATION);
    return 0;
}
