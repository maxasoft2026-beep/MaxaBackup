; MaxaBackup installer (Inno Setup 7). Built by build.ps1:
;   ISCC.exe /DAppVersion=0.2.1 /DDistDir=..\dist\MaxaBackup /O..\dist installer\MaxaBackup.iss
; Installs the window and the service into Program Files, registers the Windows service "MaxaBackup"
; (automatic start, restart after a crash) and makes shortcuts. An upgrade keeps all settings and copies.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef DistDir
  #define DistDir "..\dist\MaxaBackup"
#endif

[Setup]
AppId={{6F1C2B7E-4A2D-4E8B-9C51-3D7A0E2F9B14}
AppName=MaxaBackup
AppVersion={#AppVersion}
AppVerName=MaxaBackup {#AppVersion}
AppPublisher=Maxa Soft
AppPublisherURL=https://maxasoft.app
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\MaxaBackup
DefaultGroupName=MaxaBackup
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputBaseFilename=MaxaBackup-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=yes
LanguageDetectionMethod=uilanguage
WizardSmallImageFile=maxasoft-logo.png
CloseApplications=yes
SetupIconFile=maxabackup.ico
UninstallDisplayIcon={app}\MaxaBackup.exe
UninstallDisplayName=MaxaBackup
#ifdef Sign
SignTool=maxasoft
SignedUninstaller=yes
#endif

[Languages]
; English first (default), then the other 20 languages of the program (0.8.0). The language chosen here becomes the program's language.
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "bg"; MessagesFile: "compiler:Languages\Bulgarian.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "pt"; MessagesFile: "compiler:Languages\Portuguese.isl"
Name: "pt_BR"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "nl"; MessagesFile: "compiler:Languages\Dutch.isl"
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "cs"; MessagesFile: "compiler:Languages\Czech.isl"
Name: "hu"; MessagesFile: "compiler:Languages\Hungarian.isl"
Name: "ro"; MessagesFile: "lang\ro.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "el"; MessagesFile: "lang\el.isl"
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "sv"; MessagesFile: "compiler:Languages\Swedish.isl"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "ko"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "zh_CN"; MessagesFile: "lang\zh-CN.isl"
Name: "id"; MessagesFile: "lang\id.isl"

[CustomMessages]
en.NeedDotNet=MaxaBackup needs the Microsoft .NET 10 Desktop Runtime (x64), which is not installed on this computer.%n%nOpen the Microsoft download page now? Install „.NET Desktop Runtime 10“ (x64) and then run this setup again.
bg.NeedDotNet=MaxaBackup има нужда от Microsoft .NET 10 Desktop Runtime (x64), който не е инсталиран на този компютър.%n%nДа отворя ли страницата на Microsoft за изтегляне? Инсталирайте „.NET Desktop Runtime 10“ (x64) и пуснете тази инсталация отново.
en.ServiceFailed=The MaxaBackup service could not be registered or started (code %1). Backups will not run until it does.
bg.ServiceFailed=Услугата MaxaBackup не можа да се регистрира или пусне (код %1). Бекъпите няма да вървят, докато това не се оправи.
en.StartApp=Open MaxaBackup
bg.StartApp=Отвори MaxaBackup
de.NeedDotNet=MaxaBackup benötigt die Microsoft .NET 10 Desktop Runtime (x64), die auf diesem Computer nicht installiert ist.%n%nJetzt die Download-Seite von Microsoft öffnen? Installieren Sie „.NET Desktop Runtime 10“ (x64) und starten Sie dieses Setup danach erneut.
fr.NeedDotNet=MaxaBackup a besoin du Microsoft .NET 10 Desktop Runtime (x64), qui n’est pas installé sur cet ordinateur.%n%nOuvrir maintenant la page de téléchargement de Microsoft ? Installez « .NET Desktop Runtime 10 » (x64), puis relancez cette installation.
es.NeedDotNet=MaxaBackup necesita Microsoft .NET 10 Desktop Runtime (x64), que no está instalado en este equipo.%n%n¿Abrir ahora la página de descarga de Microsoft? Instale «.NET Desktop Runtime 10» (x64) y vuelva a ejecutar esta instalación.
it.NeedDotNet=MaxaBackup richiede Microsoft .NET 10 Desktop Runtime (x64), che non è installato su questo computer.%n%nAprire ora la pagina di download di Microsoft? Installa «.NET Desktop Runtime 10» (x64) e poi esegui di nuovo questa installazione.
de.ServiceFailed=Der Dienst MaxaBackup konnte nicht registriert oder gestartet werden (Code %1). Bis dahin laufen keine Sicherungen.
fr.ServiceFailed=Le service MaxaBackup n’a pas pu être enregistré ou démarré (code %1). Les sauvegardes ne s’exécuteront pas tant que ce n’est pas réglé.
es.ServiceFailed=No se ha podido registrar o iniciar el servicio MaxaBackup (código %1). Las copias no se harán hasta que se resuelva.
it.ServiceFailed=Non è stato possibile registrare o avviare il servizio MaxaBackup (codice %1). I backup non verranno eseguiti finché non si risolve.
de.StartApp=MaxaBackup öffnen
fr.StartApp=Ouvrir MaxaBackup
es.StartApp=Abrir MaxaBackup
it.StartApp=Apri MaxaBackup
en.DeleteData=Delete also the settings, the saved passwords and the history of MaxaBackup?%n%nThe backups themselves are not touched. If an archive has a password that you do not know by heart, choose No.
bg.DeleteData=Да се изтрият ли и настройките, запазените пароли и историята на MaxaBackup?%n%nСамите бекъпи не се пипат. Ако архив има парола, която не знаете наизуст, изберете „Не“.
de.DeleteData=Auch die Einstellungen, die gespeicherten Passwörter und den Verlauf von MaxaBackup löschen?%n%nDie Sicherungen selbst bleiben unberührt. Wenn ein Archiv ein Passwort hat, das Sie nicht auswendig kennen, wählen Sie „Nein“.
fr.DeleteData=Supprimer aussi les réglages, les mots de passe enregistrés et l’historique de MaxaBackup ?%n%nLes sauvegardes elles-mêmes ne sont pas touchées. Si une archive a un mot de passe que vous ne connaissez pas par cœur, choisissez Non.
es.DeleteData=¿Eliminar también los ajustes, las contraseñas guardadas y el historial de MaxaBackup?%n%nLas copias no se tocan. Si un archivo comprimido tiene una contraseña que no sabe de memoria, elija No.
it.DeleteData=Eliminare anche le impostazioni, le password salvate e la cronologia di MaxaBackup?%n%nI backup non vengono toccati. Se un archivio ha una password che non conosci a memoria, scegli No.
pt.NeedDotNet=O MaxaBackup precisa do Microsoft .NET 10 Desktop Runtime (x64), que não está instalado neste computador.%n%nAbrir agora a página de transferência da Microsoft? Instale o «.NET Desktop Runtime 10» (x64) e execute novamente esta instalação.
pt_BR.NeedDotNet=O MaxaBackup precisa do Microsoft .NET 10 Desktop Runtime (x64), que não está instalado neste computador.%n%nAbrir agora a página de download da Microsoft? Instale o “.NET Desktop Runtime 10” (x64) e execute esta instalação novamente.
nl.NeedDotNet=MaxaBackup heeft de Microsoft .NET 10 Desktop Runtime (x64) nodig, die niet op deze computer is geïnstalleerd.%n%nNu de downloadpagina van Microsoft openen? Installeer “.NET Desktop Runtime 10” (x64) en start deze installatie daarna opnieuw.
pl.NeedDotNet=MaxaBackup wymaga Microsoft .NET 10 Desktop Runtime (x64), którego nie ma na tym komputerze.%n%nOtworzyć teraz stronę pobierania firmy Microsoft? Zainstaluj „.NET Desktop Runtime 10” (x64), a potem uruchom ponownie ten instalator.
cs.NeedDotNet=MaxaBackup potřebuje Microsoft .NET 10 Desktop Runtime (x64), který v tomto počítači není nainstalován.%n%nOtevřít nyní stránku společnosti Microsoft ke stažení? Nainstalujte „.NET Desktop Runtime 10“ (x64) a poté tuto instalaci spusťte znovu.
hu.NeedDotNet=A MaxaBackup programhoz szükség van a Microsoft .NET 10 Desktop Runtime (x64) összetevőre, amely nincs telepítve ezen a számítógépen.%n%nMegnyitja most a Microsoft letöltési oldalát? Telepítse a „.NET Desktop Runtime 10” (x64) csomagot, majd futtassa újra ezt a telepítőt.
ro.NeedDotNet=MaxaBackup are nevoie de Microsoft .NET 10 Desktop Runtime (x64), care nu este instalat pe acest computer.%n%nDeschideți acum pagina de descărcare Microsoft? Instalați „.NET Desktop Runtime 10” (x64), apoi rulați din nou acest program de instalare.
ru.NeedDotNet=Для MaxaBackup нужен Microsoft .NET 10 Desktop Runtime (x64), который не установлен на этом компьютере.%n%nОткрыть страницу загрузки Microsoft? Установите «.NET Desktop Runtime 10» (x64) и запустите эту установку снова.
el.NeedDotNet=Το MaxaBackup χρειάζεται το Microsoft .NET 10 Desktop Runtime (x64), το οποίο δεν είναι εγκατεστημένο σε αυτόν τον υπολογιστή.%n%nΝα ανοίξει τώρα η σελίδα λήψης της Microsoft; Εγκαταστήστε το «.NET Desktop Runtime 10» (x64) και εκτελέστε ξανά αυτή την εγκατάσταση.
tr.NeedDotNet=MaxaBackup için bu bilgisayarda yüklü olmayan Microsoft .NET 10 Desktop Runtime (x64) gerekir.%n%nMicrosoft indirme sayfası şimdi açılsın mı? “.NET Desktop Runtime 10” (x64) paketini kurun ve ardından bu kurulumu yeniden çalıştırın.
sv.NeedDotNet=MaxaBackup behöver Microsoft .NET 10 Desktop Runtime (x64), som inte är installerat på den här datorn.%n%nÖppna Microsofts nedladdningssida nu? Installera ”.NET Desktop Runtime 10” (x64) och kör sedan den här installationen igen.
ja.NeedDotNet=MaxaBackup には Microsoft .NET 10 Desktop Runtime (x64) が必要ですが、このコンピューターにはインストールされていません。%n%nMicrosoft のダウンロードページを開きますか？「.NET Desktop Runtime 10」（x64）をインストールしてから、このセットアップをもう一度実行してください。
ko.NeedDotNet=MaxaBackup에는 Microsoft .NET 10 Desktop Runtime(x64)이 필요하지만 이 컴퓨터에 설치되어 있지 않습니다.%n%n지금 Microsoft 다운로드 페이지를 열까요? ‘.NET Desktop Runtime 10’(x64)을 설치한 뒤 이 설치 프로그램을 다시 실행하세요.
zh_CN.NeedDotNet=MaxaBackup 需要 Microsoft .NET 10 Desktop Runtime (x64)，但此电脑上尚未安装。%n%n现在打开 Microsoft 的下载页面吗？请安装“.NET Desktop Runtime 10”（x64），然后重新运行此安装程序。
id.NeedDotNet=MaxaBackup memerlukan Microsoft .NET 10 Desktop Runtime (x64), yang belum terinstal di komputer ini.%n%nBuka halaman unduhan Microsoft sekarang? Instal “.NET Desktop Runtime 10” (x64), lalu jalankan lagi penginstal ini.
pt.ServiceFailed=Não foi possível registar ou iniciar o serviço MaxaBackup (código %1). As cópias não serão feitas enquanto isso não for resolvido.
pt_BR.ServiceFailed=Não foi possível registrar ou iniciar o serviço MaxaBackup (código %1). Os backups não serão feitos até que isso seja resolvido.
nl.ServiceFailed=De MaxaBackup-service kon niet worden geregistreerd of gestart (code %1). Tot dat is opgelost, worden er geen back-ups gemaakt.
pl.ServiceFailed=Nie udało się zarejestrować lub uruchomić usługi MaxaBackup (kod %1). Dopóki to nie zostanie naprawione, kopie nie będą wykonywane.
cs.ServiceFailed=Službu MaxaBackup se nepodařilo zaregistrovat nebo spustit (kód %1). Dokud se to nevyřeší, zálohy nepoběží.
hu.ServiceFailed=A MaxaBackup szolgáltatást nem sikerült regisztrálni vagy elindítani (kód: %1). Amíg ez nem oldódik meg, nem készülnek mentések.
ro.ServiceFailed=Serviciul MaxaBackup nu a putut fi înregistrat sau pornit (cod %1). Până la rezolvare, copiile nu se vor face.
ru.ServiceFailed=Не удалось зарегистрировать или запустить службу MaxaBackup (код %1). Пока это не исправлено, копирование выполняться не будет.
el.ServiceFailed=Δεν ήταν δυνατή η καταχώριση ή η εκκίνηση της υπηρεσίας MaxaBackup (κωδικός %1). Μέχρι να διορθωθεί, δεν θα δημιουργούνται αντίγραφα.
tr.ServiceFailed=MaxaBackup hizmeti kaydedilemedi veya başlatılamadı (kod %1). Bu düzelene kadar yedekler alınmaz.
sv.ServiceFailed=Tjänsten MaxaBackup kunde inte registreras eller startas (kod %1). Säkerhetskopieringar körs inte förrän det är löst.
ja.ServiceFailed=MaxaBackup サービスを登録または開始できませんでした（コード %1）。解決するまでバックアップは実行されません。
ko.ServiceFailed=MaxaBackup 서비스를 등록하거나 시작할 수 없습니다(코드 %1). 해결될 때까지 백업이 실행되지 않습니다.
zh_CN.ServiceFailed=无法注册或启动 MaxaBackup 服务（代码 %1）。解决之前不会执行备份。
id.ServiceFailed=Layanan MaxaBackup tidak dapat didaftarkan atau dimulai (kode %1). Pencadangan tidak akan berjalan sampai ini diperbaiki.
pt.StartApp=Abrir o MaxaBackup
pt_BR.StartApp=Abrir o MaxaBackup
nl.StartApp=MaxaBackup openen
pl.StartApp=Otwórz MaxaBackup
cs.StartApp=Otevřít MaxaBackup
hu.StartApp=A MaxaBackup megnyitása
ro.StartApp=Deschide MaxaBackup
ru.StartApp=Открыть MaxaBackup
el.StartApp=Άνοιγμα του MaxaBackup
tr.StartApp=MaxaBackup’ı aç
sv.StartApp=Öppna MaxaBackup
ja.StartApp=MaxaBackup を開く
ko.StartApp=MaxaBackup 열기
zh_CN.StartApp=打开 MaxaBackup
id.StartApp=Buka MaxaBackup
pt.DeleteData=Eliminar também as definições, as palavras-passe guardadas e o histórico do MaxaBackup?%n%nAs cópias em si não são alteradas. Se um arquivo tiver uma palavra-passe que não sabe de cor, escolha Não.
pt_BR.DeleteData=Excluir também as configurações, as senhas salvas e o histórico do MaxaBackup?%n%nOs backups em si não são alterados. Se um arquivo compactado tiver uma senha que você não sabe de cor, escolha Não.
nl.DeleteData=Ook de instellingen, de opgeslagen wachtwoorden en de geschiedenis van MaxaBackup verwijderen?%n%nDe back-ups zelf blijven ongemoeid. Kies Nee als een archief een wachtwoord heeft dat u niet uit het hoofd kent.
pl.DeleteData=Usunąć także ustawienia, zapisane hasła i historię MaxaBackup?%n%nSame kopie pozostaną nietknięte. Jeśli archiwum ma hasło, którego nie znasz na pamięć, wybierz Nie.
cs.DeleteData=Odstranit také nastavení, uložená hesla a historii MaxaBackup?%n%nSamotných záloh se to nedotkne. Pokud má některý archiv heslo, které neznáte zpaměti, zvolte Ne.
hu.DeleteData=Törli a MaxaBackup beállításait, mentett jelszavait és előzményeit is?%n%nMaguk a mentések érintetlenek maradnak. Ha egy archívumnak olyan jelszava van, amelyet nem tud fejből, válassza a Nem lehetőséget.
ro.DeleteData=Ștergeți și setările, parolele salvate și istoricul MaxaBackup?%n%nCopiile în sine nu sunt atinse. Dacă o arhivă are o parolă pe care nu o știți pe de rost, alegeți Nu.
ru.DeleteData=Удалить также настройки, сохранённые пароли и историю MaxaBackup?%n%nСами копии не затрагиваются. Если у архива есть пароль, который вы не помните наизусть, выберите «Нет».
el.DeleteData=Διαγραφή και των ρυθμίσεων, των αποθηκευμένων κωδικών και του ιστορικού του MaxaBackup;%n%nΤα ίδια τα αντίγραφα δεν επηρεάζονται. Αν κάποιο συμπιεσμένο έχει κωδικό που δεν τον ξέρετε απ’ έξω, επιλέξτε «Όχι».
tr.DeleteData=MaxaBackup ayarları, kayıtlı parolaları ve geçmişi de silinsin mi?%n%nYedeklerin kendisine dokunulmaz. Bir arşivin ezbere bilmediğiniz bir parolası varsa Hayır’ı seçin.
sv.DeleteData=Ta även bort inställningarna, de sparade lösenorden och historiken för MaxaBackup?%n%nSjälva säkerhetskopiorna rörs inte. Om ett arkiv har ett lösenord som du inte kan utantill, välj Nej.
ja.DeleteData=MaxaBackup の設定、保存されたパスワード、履歴も削除しますか？%n%nバックアップ自体はそのまま残ります。覚えていないパスワードが付いたアーカイブがある場合は、「いいえ」を選んでください。
ko.DeleteData=MaxaBackup의 설정, 저장된 암호, 기록도 삭제할까요?%n%n백업 자체는 그대로 유지됩니다. 외우지 못하는 암호가 걸린 압축 파일이 있으면 ‘아니요’를 선택하세요.
zh_CN.DeleteData=同时删除 MaxaBackup 的设置、已保存的密码和历史记录吗？%n%n备份本身不受影响。如果某个压缩包的密码您记不住，请选择“否”。
id.DeleteData=Hapus juga pengaturan, kata sandi yang tersimpan, dan riwayat MaxaBackup?%n%nCadangannya sendiri tidak disentuh. Jika sebuah arsip memiliki kata sandi yang tidak Anda hafal, pilih Tidak.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#DistDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
; The installer keeps a copy of itself with its signature, so this computer can update others remotely
; ("Update" in the window). Without the .sig next to the setup no copy is kept.
Source: "{srcexe}"; DestDir: "{app}\update"; DestName: "MaxaBackup-Setup-{#AppVersion}.exe"; Flags: external ignoreversion; Check: SignatureNextToSetup
Source: "{srcexe}.sig"; DestDir: "{app}\update"; DestName: "MaxaBackup-Setup-{#AppVersion}.exe.sig"; Flags: external ignoreversion skipifsourcedoesntexist

[InstallDelete]
Type: files; Name: "{app}\update\MaxaBackup-Setup-*"

[Icons]
Name: "{autoprograms}\MaxaBackup"; Filename: "{app}\MaxaBackup.exe"
Name: "{autodesktop}\MaxaBackup"; Filename: "{app}\MaxaBackup.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\MaxaBackup.exe"; Description: "{cm:StartApp}"; Flags: postinstall nowait skipifsilent shellexec

[UninstallRun]
; The service and the windows are stopped in CurUninstallStepChanged. What an interrupted backup left in Windows:
Filename: "{app}\MaxaBackup.Service.exe"; Parameters: "--cleanup"; Flags: runhidden waituntilterminated skipifdoesntexist; RunOnceId: "Snapshots"
Filename: "{sys}\sc.exe"; Parameters: "delete MaxaBackup"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteService"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""MaxaBackup remote management"""; Flags: runhidden waituntilterminated; RunOnceId: "DeleteFirewallRule"

[Code]
const
  ServiceName = 'MaxaBackup';

function SignatureNextToSetup: Boolean;
begin
  Result := FileExists(ExpandConstant('{srcexe}') + '.sig');
end;

function HasDesktopRuntime10: Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), FindRec) then
  try
    repeat
      if FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then Result := True;
    until Result or not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

function InitializeSetup: Boolean;
var
  Code: Integer;
begin
  Result := HasDesktopRuntime10;
  if not Result then
    if SuppressibleMsgBox(CustomMessage('NeedDotNet'), mbConfirmation, MB_YESNO, IDNO) = IDYES then
      ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/10.0', '', '', SW_SHOWNORMAL, ewNoWait, Code);
end;

function Sc(const Params: String): Integer;
begin
  if not Exec(ExpandConstant('{sys}\sc.exe'), Params, '', SW_HIDE, ewWaitUntilTerminated, Result) then
    Result := -1;
end;

var
  ServiceStoppedBySetup: Boolean;

// The quiet setup closes the window: the sessions where it was open are written down, and the new service
// opens it there again (0.8.1). Nothing is written when no window was open, so going back keeps the list.
procedure RememberWindows;
var
  Wmi, List, P: Variant;
  I: Integer;
  Sessions, Dir: String;
begin
  Sessions := '';
  try
    Wmi := CreateOleObject('WbemScripting.SWbemLocator');
    Wmi := Wmi.ConnectServer('.', 'root\cimv2');
    List := Wmi.ExecQuery('SELECT * FROM Win32_Process WHERE Name = ''MaxaBackup.exe''');
    for I := 0 to List.Count - 1 do begin
      P := List.ItemIndex(I);
      if not VarIsNull(P.ExecutablePath) then
        if CompareText(P.ExecutablePath, ExpandConstant('{app}\MaxaBackup.exe')) = 0 then
          Sessions := Sessions + IntToStr(P.SessionId) + #13#10;
    end;
  except
    Log('RememberWindows: ' + GetExceptionMessage);
  end;
  Dir := ExpandConstant('{commonappdata}\MaxaBackup');
  if (Sessions <> '') and DirExists(Dir) then
    SaveStringToFile(Dir + '\reopen-window.txt', Sessions, False);
end;

// Before files are copied: stop the service (an upgrade must replace its files).
// A silent update (sent by another computer, run by the service in session 0) cannot close a MaxaBackup
// window open in a user's session (Restart Manager: "Session Mismatch"), and that window holds the files.
// So the silent setup closes such windows itself (0.2.7); an interactive setup asks as usual.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  if Sc('stop ' + ServiceName) = 0 then
  begin
    ServiceStoppedBySetup := True;
    Sleep(3000);
  end;
  // A remote desktop session still open: its screen helper would keep its file locked (0.3.0).
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM MaxaBackup.Desktop.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if WizardSilent then
  begin
    RememberWindows;
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM MaxaBackup.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Sleep(1000);
  end;
end;

// Whatever happened (failure, rollback, cancel): a service this setup stopped is started again,
// so a failed update never leaves the backups switched off (0.2.7).
procedure DeinitializeSetup;
var
  Code: Integer;
begin
  if ServiceStoppedBySetup then
  begin
    Code := Sc('start ' + ServiceName);
    Log('Service start after setup: ' + IntToStr(Code));
  end;
end;

// The program starts in the language chosen in the setup. Only on a first install:
// an existing settings.json (an upgrade) is never touched.
procedure WriteFirstSettings;
var
  Dir, FileName, Lang: String;
  Code: Integer;
begin
  Dir := ExpandConstant('{commonappdata}\MaxaBackup');
  FileName := Dir + '\settings.json';
  Lang := ActiveLanguage;
  StringChangeEx(Lang, '_', '-', True); // here pt_BR and zh_CN, in the program pt-BR and zh-CN
  if FileExists(FileName) then Exit;
  ForceDirectories(Dir);
  SaveStringToFile(FileName, '{ "Language": "' + Lang + '" }', False);
  // The service uses only settings that belong to the administrators.
  Exec(ExpandConstant('{sys}\icacls.exe'), '"' + FileName + '" /setowner *S-1-5-32-544', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

procedure RegisterService;
var
  BinPath: String;
  Code: Integer;
begin
  // The path is quoted inside the value, so a path with spaces cannot be misread.
  BinPath := 'binPath= "\"' + ExpandConstant('{app}') + '\MaxaBackup.Service.exe\""';
  Code := Sc('create ' + ServiceName + ' ' + BinPath + ' start= auto DisplayName= "MaxaBackup"');
  if Code = 1073 then // already exists (upgrade or test install): point it here
    Code := Sc('config ' + ServiceName + ' ' + BinPath + ' start= auto DisplayName= "MaxaBackup"');
  Sc('description ' + ServiceName + ' "Maxa Soft backup service: schedule, copies, checks."');
  Sc('failure ' + ServiceName + ' reset= 86400 actions= restart/60000/restart/60000/restart/300000');
  if Code = 0 then Code := Sc('start ' + ServiceName);
  if (Code <> 0) and (Code <> 1056) then // 1056 = already running
    SuppressibleMsgBox(FmtMessage(CustomMessage('ServiceFailed'), [IntToStr(Code)]), mbError, MB_OK, IDOK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    WriteFirstSettings;
    RegisterService;
  end;
end;

// Our running programs: only those started from our folder. With Stop they are ended by force.
function Running(const Stop: Boolean): Integer;
var
  Wmi, List, P: Variant;
  I: Integer;
  Path, Folder: String;
begin
  Result := 0;
  Folder := Lowercase(ExpandConstant('{app}')) + '\';
  try
    Wmi := CreateOleObject('WbemScripting.SWbemLocator');
    Wmi := Wmi.ConnectServer('.', 'root\cimv2');
    // Only by our names: asking about every process one by one takes seconds.
    List := Wmi.ExecQuery('SELECT * FROM Win32_Process WHERE Name LIKE ''MaxaBackup%'' OR Name = ''7z.exe''');
    for I := 0 to List.Count - 1 do begin
      P := List.ItemIndex(I);
      if not VarIsNull(P.ExecutablePath) then begin
        Path := Lowercase(P.ExecutablePath);
        if (Pos(Folder, Path) = 1) and (Pos('unins', ExtractFileName(Path)) <> 1) then begin
          Result := Result + 1;
          if Stop then P.Terminate();
        end;
      end;
    end;
  except
    Log('Running: ' + GetExceptionMessage);
  end;
end;

// Clean uninstall (0.8.0): first politely, then by force; nothing of the program stays running or on the disk.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code, I: Integer;
  Data: String;
begin
  if CurUninstallStep = usUninstall then begin
    Sc('stop ' + ServiceName);
    // The service ends a running backup in up to 30 seconds. The window is asked again: one that is just opening does not hear it.
    for I := 0 to 34 do begin
      if Running(False) = 0 then Break;
      if I mod 4 = 0 then Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM MaxaBackup.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
      Sleep(1000);
    end;
    if Running(True) > 0 then begin
      Log('Stopped by force');
      Sleep(2000);
    end;
  end;
  if CurUninstallStep = usPostUninstall then begin
    Data := ExpandConstant('{commonappdata}\MaxaBackup');
    if not DirExists(Data) then Exit;
    // The settings hold the passwords of the archives: without a person to ask they stay.
    if not UninstallSilent then
      if MsgBox(CustomMessage('DeleteData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then begin
        DelTree(Data, True, True, True);
        Exit;
      end;
    DelTree(Data + '\logs', True, True, True);
    DelTree(Data + '\update', True, True, True);
    DelTree(Data + '\update-auto', True, True, True);
    DeleteFile(Data + '\snapshots.json');
    RemoveDir(Data + '\snapshots');
    DeleteFile(Data + '\disks.json');
    DeleteFile(Data + '\health.json');
    RemoveDir(Data);
  end;
end;
