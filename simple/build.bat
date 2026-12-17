@echo off
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe
if exist SharkMaidPet.exe del SharkMaidPet.exe
"%CSC%" /nologo /codepage:65001 /target:winexe /out:SharkMaidPet.exe /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /resource:assets\pet_front.png,pet_front.png /resource:assets\pet_side.png,pet_side.png /resource:assets\pet_back.png,pet_back.png /resource:assets\frame_drink.png,frame_drink.png /resource:assets\frame_happy.png,frame_happy.png /resource:assets\frame_stretch.png,frame_stretch.png /resource:assets\frame_walk.png,frame_walk.png /resource:assets\frame_jump.png,frame_jump.png /resource:assets\frame_flip1.png,frame_flip1.png /resource:assets\frame_flip2.png,frame_flip2.png /resource:assets\frame_flip3.png,frame_flip3.png SharkMaidPet.cs
if exist SharkMaidPet.exe (
  echo Build OK, starting SharkMaidPet. She hides in the tray; right-click tray icon to call her.
  start SharkMaidPet.exe
) else (
  echo Build FAILED. Please send me the error above.
)
pause
