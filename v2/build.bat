@echo off
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe
if exist SharkMaidPet.exe del SharkMaidPet.exe
"%CSC%" /nologo /codepage:65001 /target:winexe /out:SharkMaidPet.exe /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /resource:pet_front.png /resource:pet_side.png /resource:pet_back.png /resource:frame_drink.png /resource:frame_happy.png /resource:frame_stretch.png /resource:frame_walk.png /resource:frame_jump.png /resource:frame_flip1.png /resource:frame_flip2.png /resource:frame_flip3.png /resource:frame_bath.png /resource:frame_feed.png /resource:frame_dizzy.png /resource:frame_para.png /resource:frame_rope.png /resource:frame_rope2.png /resource:frame_rope3.png /resource:frame_prone.png /resource:frame_prone_blink.png /resource:frame_prone_tailup.png /resource:frame_prone_dizzy.png SharkMaidPet.cs
if exist SharkMaidPet.exe (
  echo Build OK, starting SharkMaidPet. She hides in the tray; right-click tray icon to call her.
  start SharkMaidPet.exe
) else (
  echo Build FAILED. Please send me the error above.
)
pause
