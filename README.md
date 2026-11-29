# Packstation Simulator

Eine ASP.NET-Core-MVC-Anwendung für den Ablauf einer Paketstation, entwickelt in **F#** auf .NET 10. Das Projekt verbindet eine MySQL-Datenbank, E-Mail-Benachrichtigungen und optional eine Raspberry-Pi-/Servo-Ansteuerung.

## Rollen und Zugriff

Die MVC-Aktionen werden zentral durch einen Autorisierungsfilter geprüft:

| Rolle | Zugriff |
| --- | --- |
| Owner | Vollzugriff; Benutzerverwaltung und Anlegen/Löschen von Konten sind dem Owner vorbehalten |
| Admin | Admin- und Mitarbeiterbereiche; das bei der Erstellung gesetzte temporäre Passwort muss beim ersten Anmelden geändert werden |
| User, Sender, Recipient | Kundenfunktionen wie Profil, Versand und Sendungsverfolgung; kein Zugriff auf Admin- oder Mitarbeiterbereiche |

Das erste registrierte Konto wird zum Owner. Weitere Registrierungen erhalten Kundenrechte und müssen über den Aktivierungscode freigeschaltet werden.

## Voraussetzungen und Start

- .NET 10 SDK
- MySQL-Server und ein Datenbankkonto, das die konfigurierte Datenbank erstellen und verwenden darf
- Python 3 auf dem Raspberry Pi, falls die optionale Hardwareanbindung genutzt wird

Zugangsdaten gehören nicht in Git. Lege sie lokal als Umgebungsvariablen oder in einem Secret Manager ab. Beispiel für PowerShell:

```powershell
$env:ConnectionStrings__Admin = "server=localhost;port=3306;user id=<db-user>;password=<db-password>;charset=utf8mb4;"
$env:Db__Database = "PackstationDb"
$env:EmailSettings__SmtpHost = "<smtp-host>"
$env:EmailSettings__SmtpPort = "587"
$env:EmailSettings__SmtpUser = "<smtp-user>"
$env:EmailSettings__SmtpPassword = "<smtp-password>"
$env:EmailSettings__FromAddress = "<sender-address>"
dotnet run
```

`appsettings.json` enthält absichtlich keine Konten- oder Dienstpasswörter. Beim Start legt die Anwendung die konfigurierte Datenbank und Tabellen an. E-Mail-Einstellungen sind nur erforderlich, wenn E-Mail-Funktionen verwendet werden.

## Raspberry Pi (optional)

Die Skripte in `raspberry-pi/` verwenden einen Adafruit-PWM-/Servo-Treiber mit 16 Kanälen über I2C und Adafruit CircuitPython ServoKit. Aktiviere I2C auf dem Pi und prüfe die Mechanik sowie die Öffnungs- und Schließwinkel zunächst ohne angeschlossene Paketfächer.

Die SSH-Verbindung wird über `RaspberryPi__Host`, `RaspberryPi__Port`, `RaspberryPi__User`, `RaspberryPi__PrivateKeyPath`, `RaspberryPi__HostKeyFingerprint`, `RaspberryPi__PythonPath` und `RaspberryPi__ScriptPath` konfiguriert. Verwende einen SSH-Schlüssel, verifiziere den **SHA-256-Host-Key-Fingerprint** über einen vertrauenswürdigen Weg und lege den privaten Schlüssel nicht im Repository ab. Die Fachnummern 1–16 entsprechen den Servo-Kanälen 0–15.

## Sicherheit und Daten

Dieses Projekt ist ein Prototyp und nicht für den produktiven Einsatz mit echten Konten oder Paketen freigegeben. Die aktuelle Passwortspeicherung und -prüfung ist nicht produktionsreif; vor einem realen Einsatz muss sie durch einen bewährten adaptiven Passwort-Hasher ersetzt und die Datenbank migriert werden. Verwende bis dahin keine echten Passwörter oder persönlichen Daten.

Konfigurationsdateien mit lokalen Zugangsdaten, Build-Ausgaben und hochgeladene Profilbilder werden nicht in Git aufgenommen. Textdateien sind UTF-8-kodiert; für deutsche Texte bitte insbesondere **Ä Ö Ü ä ö ü ß** unverändert erhalten. MySQL-Verbindungen verwenden `utf8mb4`.

## Projekt und Mitwirkende

Das Projekt wird von **Ahmad-amk7** betreut und mit Unterstützung von **GitHub Copilot** organisiert, geprüft und für GitHub vorbereitet. Vielen Dank an Microsoft für die Bereitstellung von GitHub Copilot.

---

## English

An ASP.NET Core MVC parcel-station simulator written in **F#** for .NET 10, with MySQL persistence, email notifications, and optional Raspberry Pi/servo support. A global MVC filter restricts the admin and employee areas to Admin and Owner accounts; user management is Owner-only. The first registered account becomes the Owner, while later customer accounts require email activation.

Run with the .NET 10 SDK and MySQL. Configure `ConnectionStrings__Admin` and `Db__Database` as environment variables; configure `EmailSettings__*` only when email is needed. Never commit credentials. The app creates its database and tables at startup.

This is a prototype, not production-ready: password storage and verification must be replaced with a vetted adaptive password hasher before using real accounts or personal data. User uploads, local credentials, and build output are excluded from Git. Text files use UTF-8 and database connections use `utf8mb4`.

Maintained by **Ahmad-amk7**, with GitHub Copilot assisting with organization, review, and GitHub preparation. Thanks to Microsoft for providing GitHub Copilot.

## العربية

محاكي لمحطة الطرود مبني باستخدام ASP.NET Core MVC ومكتوب بلغة **F#** على .NET 10، مع قاعدة MySQL وإشعارات البريد الإلكتروني ودعم اختياري للراسبيري باي ومحركات السيرفو. يفرض مرشح التفويض صلاحيات منفصلة؛ مناطق الإدارة والموظفين متاحة للأدمن والمالك فقط، وإدارة الحسابات للمالك وحده. أول حساب مسجل يصبح المالك، وتتطلب الحسابات اللاحقة تفعيل البريد الإلكتروني.

يتطلب التشغيل .NET 10 وMySQL. اضبط `ConnectionStrings__Admin` و`Db__Database` كمتغيرات بيئة، وأضف إعدادات `EmailSettings__*` عند الحاجة للبريد. لا تحفظ بيانات الدخول في Git. ينشئ التطبيق قاعدة البيانات والجداول عند التشغيل.

هذا نموذج أولي وليس جاهزاً للإنتاج؛ تخزين كلمات المرور والتحقق منها يحتاجان إلى استبدال بخوارزمية تجزئة تكيفية موثوقة قبل استخدام حسابات أو بيانات شخصية حقيقية. تستبعد Git ملفات البناء وبيانات الدخول المحلية وملفات المستخدمين المرفوعة. الترميز النصي UTF-8 واتصال قاعدة البيانات يستخدم `utf8mb4`.

المشروع بإشراف **Ahmad-amk7**، وبمساعدة GitHub Copilot في التنظيم والمراجعة والتحضير للنشر على GitHub. شكراً لمايكروسوفت على توفير GitHub Copilot.

<!-- Attribution marker: Ahmad-amk7 | PackstationFsharp -->
