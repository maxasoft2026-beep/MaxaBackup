# MaxaBackup

**English** · [Български](#български)

Free, open-source backup for Windows. It keeps copies of your folders on another disk, a USB disk, a network folder (NAS) or a Google Drive folder, works by itself on a schedule, reads every new copy back and tells you when something is wrong.

- **Download, help and checksums:** https://maxasoft.app/en/windows/maxabackup/
- **License:** MIT · **Publisher:** MaxaSoft · contains [7-Zip](https://www.7-zip.org/) by Igor Pavlov (GNU LGPL)

## Features

- **Several places for one task**, each with its own method and schedule: a disk of the computer, an external disk (known by its serial number, not by its letter), a NAS with its own user and no drive letter, the folder of Google Drive for desktop.
- **Copy of the files** with older versions, or **7-Zip archives**: full, incremental or differential, with a password if you want one.
- **Open files** are read from a Windows snapshot (VSS) on NTFS and ReFS disks.
- **Every new copy is checked**: read back and compared. From time to time the old copies are read again and a few files are restored as a test.
- **Whole folders or single files**; folders and files that are not needed are excluded with the mouse.
- **Duplicate files**: a list of the files with the same content and the space they take, made from the last backup. Nothing is deleted.
- **Restore** into a folder you choose, never over the originals. The copies also open without MaxaBackup: in Explorer or with 7-Zip.
- **Disks and RAID:** a warning about a failing disk, a missing disk or a broken Windows mirror.
- **Mail alerts** through your own mail account: a failed backup, no successful backup for too long, a short daily report.
- **Other computers:** manage MaxaBackup on a paired computer, with remote desktop, in the local network or over a VPN.
- **Pause and continue**, time left, statistics of every run, a warning when a memory stick is the only place.
- **Quiet automatic updates**, only signed files, never during a backup, with automatic return to the previous version if the new one does not start.
- **21 languages:** Bulgarian, English, German, French, Spanish, Italian, Portuguese, Portuguese (Brazil), Dutch, Polish, Czech, Hungarian, Romanian, Russian, Greek, Turkish, Swedish, Japanese, Korean, Chinese (Simplified) and Indonesian.

## Security and privacy

- No account, no cloud of ours, no telemetry. Once a day the service asks maxasoft.app for a new version and sends only the name and version of the program.
- Settings are in `C:\ProgramData\MaxaBackup`, for SYSTEM and administrators only; passwords are encrypted with Windows DPAPI.
- Remote management is **off by default** and can be switched on only at the computer itself. Pairing with a one-time code of 12 characters (3 days, closed after 5 wrong tries) that never travels over the network; then TLS 1.2/1.3 with a certificate on each side. Connections only from private, VPN and link-local addresses.
- While someone sees the screen of a computer, a red bar there says who, with a **Disconnect** button.
- Nobody can open an archive without its password, including us.

## Requirements

Windows 10 or 11 (or Windows Server 2016 and later), 64-bit, and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64). The setup says if it is missing.

## How it is built

| Project | What |
|---|---|
| `src/MaxaBackup.Core` | methods, checks, restore, schedule, mail, remote management, the texts (`Languages/<code>.txt`) |
| `src/MaxaBackup.Service` | Windows service “MaxaBackup” (LocalSystem): does all the work |
| `src/MaxaBackup.App` | the window (WPF) |
| `src/MaxaBackup.Desktop` | the screen helper for remote desktop |
| `tests/MaxaBackup.Core.Tests` | tests, with real 7-Zip archives and real TLS connections |

Build: `powershell -ExecutionPolicy Bypass -File build.ps1 [-Sign]` – tests, `dist\MaxaBackup\` and `dist\MaxaBackup-Setup-<version>.exe` (.NET 10 SDK, 7-Zip, Inno Setup 7). `-Sign` uses the signing script in `MAXASOFT_SIGN`.
Trying the service without installing: `MaxaBackup.Service.exe --test-data C:\Temp\MBTest` (own data folder and pipe, only 127.0.0.1, no firewall change).

## Support

MaxaBackup is free. If it is useful to you, you can [support it](https://maxasoft.app/en/windows/maxabackup/#donate).

---

## Български

Безплатна програма с отворен код за резервни копия на Windows. Пази копия на вашите папки на друг диск, USB диск, мрежова папка (NAS) или папка на Google Drive, работи сама по график, прочита всяко ново копие и ви казва, когато нещо не е наред.

- **Изтегляне, помощ и контролни суми:** https://maxasoft.app/windows/maxabackup/
- **Лиценз:** MIT · **Издател:** MaxaSoft · съдържа [7-Zip](https://www.7-zip.org/) от Игор Павлов (GNU LGPL)

### Възможности

- **Няколко места за една задача**, всяко със свой начин и график: диск на компютъра, външен диск (познава се по серийния номер, не по буквата), NAS със собствен потребител и без буква, папката на Google Drive за компютър.
- **Копие на файловете** с по-стари версии или **архиви 7-Zip**: пълен, добавъчен или разликов, по желание с парола.
- **Отворените файлове** се четат от снимка на Windows (VSS) на дискове с NTFS и ReFS.
- **Всяко ново копие се проверява**: прочита се и се сравнява. От време на време се препрочитат и старите копия и за проба се възстановяват няколко файла.
- **Възстановяване** в избрана от вас папка, никога върху оригиналите. Копията се отварят и без MaxaBackup: с Explorer или със 7-Zip.
- **Дискове и RAID:** предупреждение за повреждащ се диск, липсващ диск или счупено огледало на Windows.
- **Известия по имейл** през вашата поща: неуспешен бекъп, отдавна няма успешен бекъп, кратък дневен отчет.
- **Други компютри:** управление на MaxaBackup на сдвоен компютър, с отдалечен работен плот, в локалната мрежа или през VPN.
- **Пауза и продължаване**, оставащо време, статистика за всяко пускане, предупреждение, когато флашка е единственото място.
- **Тихо автоматично обновяване**, само с подписани файлове, никога по време на бекъп, с автоматично връщане към предишната версия, ако новата не тръгне.
- **21 езика.**

### Сигурност и лични данни

- Без регистрация, без наш облак, без телеметрия. Веднъж на ден услугата пита maxasoft.app за нова версия и праща само името и версията на програмата.
- Настройките са в `C:\ProgramData\MaxaBackup`, само за SYSTEM и администраторите; паролите се криптират с DPAPI на Windows.
- Отдалеченото управление е **изключено по подразбиране** и се включва само на самия компютър. Сдвояване с еднократен код от 12 знака (3 дни, спира след 5 грешни опита), който не минава по мрежата; после TLS 1.2/1.3 със сертификат от двете страни. Връзки само от частни, VPN и локални адреси.
- Докато някой гледа екрана на компютър, там има червена лента кой е, с бутон за прекъсване.
- Никой не може да отвори архив без паролата му, включително ние.

### Изисквания

Windows 10 или 11 (или Windows Server 2016 и по-нов), 64-битов, и [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64). Инсталаторът казва, ако липсва.

### Подкрепа

MaxaBackup е безплатна. Ако ви е полезна, можете да [я подкрепите](https://maxasoft.app/windows/maxabackup/#donate).
