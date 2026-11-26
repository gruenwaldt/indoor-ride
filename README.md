# Indoor Ride

Schlanke native Linux-Desktop-App mit Avalonia und .NET zum Lesen eines JOROTO X4S über BlueZ/FTMS. Die App zeigt Kadenz samt Verlauf der letzten 60 Messwerte, Fahrzeit und optionale Geschwindigkeits-/Distanzwerte an und speichert eine TCX-Datei für den manuellen Strava-Upload. Eine Leistungsanzeige gibt es nicht.

Die Oberfläche verwendet ein türkis-petrolfarbenes Trainingsdashboard mit hellen Messwertkarten und gelben Akzenten. Das Fahrradsymbol ist als Fenster-/Anwendungsicon in PNG und ICO enthalten; die SVG-Quelldatei liegt unter `Assets/`.

## Voraussetzungen

- .NET 10 SDK
- Fedora: `bluez` und `systemd` (für `bluetoothctl` und `busctl`)
- Aktiver Bluetooth-Adapter und laufender `bluetoothd`-Dienst

Die Anwendung verwendet Avalonia 11.3.22 und `Tmds.DBus` über NuGet. Der austauschbare `IIndoorBikeService` kommuniziert mit BlueZ über dessen D-Bus-API; `bluetoothctl` und `busctl` werden für Scan, Verbindung und GATT-Erkennung verwendet. Das D-Bus-Abonnement für Messwerte bleibt während des Empfangs dauerhaft geöffnet.

## Lizenz

Der Anwendungscode steht unter der MIT-Lizenz (siehe [LICENSE](LICENSE)). NuGet-Abhängigkeiten bleiben unter den jeweiligen Lizenzen ihrer Anbieter.

## Start

Im Verzeichnis `indoor-ride`:

```bash
dotnet restore IndoorRide.csproj
dotnet run --project IndoorRide.csproj
```

Oder `./run.sh` verwenden. Als Gerätename ist standardmäßig `JOROTO X4S` eingetragen; der individuelle BLE-Name und die MAC-Adresse müssen gegebenenfalls in der Oberfläche angepasst werden. Die MAC-Adresse ist standardmäßig leer. Die Einstellungen einschließlich des Watt-Faktors (`0.30` voreingestellt) liegen in `~/.config/indoor-ride/config.json`.

## Installation unter Fedora

Voraussetzungen sind ein installiertes .NET 10 SDK sowie BlueZ und systemd. Das Setup-Skript veröffentlicht die App selbstständig für `x86_64` oder `aarch64` inklusive .NET-Runtime und legt sie benutzerlokal mit Startermenü-Eintrag und App-Icon ab:

```bash
sudo dnf install bluez systemd
./install-fedora.sh
```

Danach **Indoor Ride** im Anwendungsmenü starten oder `~/.local/bin/indoor-ride` ausführen. Die Installation benötigt keine Root-Rechte; App-Einstellungen und Logs bleiben außerhalb des Installationsverzeichnisses erhalten.

## Flatpak-Bundle erstellen

Für den Flatpak-Build werden `flatpak`, `flatpak-builder`, das .NET 10 SDK und das Freedesktop SDK/Runtime 25.08 benötigt. Falls die Runtime noch nicht installiert ist:

```bash
flatpak install flathub org.freedesktop.Sdk//25.08 org.freedesktop.Platform//25.08
./build-flatpak.sh
```

Das Skript erzeugt ein lokales Bundle unter `dist/`. Es braucht kein Zertifikat oder eigenen Signaturschlüssel; lokal installieren lässt es sich mit dem vom Skript ausgegebenen `flatpak install --user --bundle`-Befehl. Flatpak-Werkzeuge werden direkt aus dem `PATH` oder – falls das Skript in einer Entwicklungs-Sandbox läuft – über `flatpak-spawn --host` auf dem Fedora-Host aufgerufen. Für Bluetooth erhält die App Zugriff auf den BlueZ-D-Bus und verwendet `flatpak-spawn --host`, um `bluetoothctl` und `busctl` des Hosts aufzurufen. Dadurch ist Host-Spawn in der Sandbox freigegeben und die Isolation gegenüber einer Flatpak-App ohne diese Berechtigung reduziert; installiere die App nur, wenn du ihrem Code vertraust.

Beim Öffnen der App startet die Verbindungssuche automatisch. Beim manuellen Trennen oder Schließen der App wird eine laufende oder pausierte Aufzeichnung zuerst gestoppt und automatisch als TCX in `~/Downloads` exportiert; erst danach wird die BLE-Verbindung getrennt bzw. das Fenster geschlossen. Auch die Schaltfläche **Stopp** speichert automatisch. Dateinamen enthalten Startzeit und werden bei Namenskollisionen nummeriert. Die Aufzeichnung startet automatisch bei erkannter Bewegung, pausiert nach 5 Sekunden ohne tatsächliche Kurbel-/Radumdrehung und wird bei erneuter Bewegung fortgesetzt. Im Stillstand zeigt die Live-Ansicht Kadenz und Geschwindigkeit als 0 an, auch wenn das Bike weiterhin unveränderte CSC-Pakete sendet. Die Schaltflächen **Verbinden** und **Trennen** sowie **Start**, **Pause**, **Weiter** und **Stopp** bleiben für manuelle Steuerung verfügbar; **Pause** kann auch nach einer automatischen Inaktivitätspause gedrückt werden, um eine manuelle Pause festzuhalten. Die Verbindung scannt nach dem konfigurierten Gerätenamen und verbindet danach mit der gefundenen BLE-Adresse. Falls der Name eine andere Adresse als die konfigurierte MAC meldet, wird die gefundene Adresse verwendet (BLE-Geräte können private/wechselnde Adressen verwenden). Falls kein Name gefunden wird, probiert die App die konfigurierte MAC als Fallback. FTMS wird bevorzugt; wenn es nicht angeboten wird, nutzt die App CSC Measurement (Cycling Speed and Cadence, UUID `0x2A5B`). Im CSC-Modus werden Kadenz aus den Kurbelumdrehungen und – falls Radumdrehungen gesendet werden – Geschwindigkeit/Distanz aufgezeichnet. Geschwindigkeit/Distanz verwenden vorläufig einen Standard-Radumfang von 2,105 m. Das Bike meldet in diesem Modus keine Watt; es werden keine Watt in der Oberfläche angezeigt und die TCX-Datei enthält nur tatsächlich verfügbare Messwerte. Proprietäre Herstellerpakete werden nicht ohne dokumentiertes Format interpretiert. **TCX speichern** öffnet weiterhin den Dateidialog für einen zusätzlichen manuellen Export.

Während einer Aufzeichnung wird zusätzlich in `~/Downloads` eine gültige TCX-Wiederherstellungsdatei mit dem Suffix `-recovery.tcx` angelegt. Sie wird beim ersten Messpunkt und danach spätestens alle fünf aufgezeichneten Messpunkte atomar aktualisiert; bei Pause und Stopp wird ein letzter Snapshot geschrieben. Nach einem Absturz kann die zuletzt gespeicherte Wiederherstellungsdatei direkt manuell zu Strava hochgeladen werden. Nach erfolgreichem regulärem TCX-Export wird sie entfernt. Scheitert der Export, bleibt die Wiederherstellungsdatei erhalten; Status und Protokoll zeigen den Pfad an.

## BlueZ-Hinweise

Das Bike muss eingeschaltet und erreichbar sein. Bei Problemen Bluetooth-Dienst und Adapterstatus prüfen:

```bash
systemctl status bluetooth
bluetoothctl show
```

Ein direkter Verbindungsversuch kann auch mit `bluetoothctl connect <MAC-Adresse>` geprüft werden. Der Benutzer benötigt Zugriff auf den System-D-Bus und die BlueZ-GATT-Schnittstelle.

## Fehlerdiagnose

Das **Verbindungsprotokoll** in der App wächst mit dem verfügbaren Fensterplatz. Beim Starten/Stoppen der Aufzeichnung wird die Anzahl gespeicherter Messpunkte angezeigt und protokolliert. Die Telemetrieanzeige signalisiert erkannte Bewegung und Stillstand; nach 5 Sekunden ohne Drehzahländerung werden Kadenz und Geschwindigkeit auf 0 gesetzt und eine laufende Aufzeichnung pausiert. Die Logdatei liegt im Benutzer-Datenordner `~/.local/share/indoor-ride/logs/indoor-ride.log`. Mit `INDOOR_RIDE_LOG_PATH` kann ein eigener Dateipfad gesetzt werden. Das Log enthält Gerätekennungen, BlueZ-Status, erkannte Messpakete und Zähler für dekodierte bzw. fehlerhafte Pakete; vor dem Teilen sollten individuelle Gerätekennungen entfernt werden.

Diese Befehle separat im Terminal prüfen:

```bash
command -v bluetoothctl busctl
systemctl status bluetooth
bluetoothctl show
bluetoothctl info <MAC-Adresse>
busctl tree --list org.bluez
```

`bluetoothctl` kommt aus BlueZ, `busctl` aus systemd. Bei „Permission denied“ muss der Prozess Zugriff auf den System-D-Bus und BlueZ haben. „Indoor Bike Data … nicht gefunden“ kann auf eine noch nicht abgeschlossene GATT-Erkennung oder fehlende FTMS-Unterstützung hindeuten; zuerst in `bluetoothctl` verbinden und dann erneut versuchen.

Wenn die Verbindung erfolgreich ist, aber FTMS nicht angeboten wird, verwendet die App CSC als Fallback. Beispielsweise weisen `0x2A5B` (CSC Measurement), `0x2A5C` (CSC Feature) und `0x2A5D` (CSC Control Point) auf Cycling Speed and Cadence hin; dies liefert Kadenz und möglicherweise Radtempo, aber keine Wattwerte. Proprietäre Characteristic-UUIDs wie `0xFFF1`/`0xFFF2` oder `0xFFxx` sind herstellerspezifisch und benötigen eine Protokollbeschreibung, bevor ihre Inhalte verlässlich decodiert werden können.

- [x] Todo 01 - gespeicherte datei prüfen
- [x] Todo 02 - watt ausblenden
- [x] Todo 03 - beim start verbinden, beim schließen trennen
- [x] Todo 04 - tcx automatisch beim stoppen nach downloads speichern
- [x] Todo 05 - interface schön machen
- [x] Todo 06 - Graph für Trittfrequenz
- [x] Todo 07 - km größer anzeigen
- [ ] Todo 08 - Settings hinter dialog menü verstecken, verbindungsprotokoll ebenso
- [x] Todo 09 - Projekt bereinigen um private details um es als MIT Lizenz freigeben zu können
- [x] Todo 10 - setup generieren um es bequem unter fedora installieren zu können
- [x] Todo 11 - Github upload
- [ ] Todo 12 - lege eine Bike Verwaltung an, die mehrere Bikes hinzufügen lässt und in einer config abspeichert. das gewählte beim nächstne appstart wieder auswählen, die auswahl als menü dropdown wo nur der bikename angezeigt wird
- [ ] Todo 13 - lass eine zieldauer eingeben, und zeige einen timer bis dahin an. speichere die zielzeit und zeige sie nach dem nächsten appstart wieder an
- [ ] Todo 14 - zeige auch die km als große kachel an
- [ ] Todo 15 - entferne den Watt faktor