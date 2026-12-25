<img src="src/PenShelf.App/Assets/penshelf.svg" width="96" alt="Ikona PenShelf">

# PenShelf

[English](README.md) | **Čeština** | [Polski](README.pl.md)

Desktopová aplikace pro správu knížek v Albi tužce. Ukazuje dostupné knížky jako knihovnu s obálkami, obsah připojené tužky i vaše vlastní zvuky pro nahrávací samolepky.

![Knihovna v PenShelfu s připojenou tužkou](docs/images/screenshot-cs.png)

> Neoficiální projekt, nemá nic společného se společností Albi.

## Co umí

- **Katalog**: knížky z [albi-katalog](https://github.com/TomOndrej/albi-katalog) (české, polské a anglické vydání) s obálkami, vyhledáváním a na každé kartě s jedním tlačítkem podle toho, co jde s knížkou udělat: nahrát, aktualizovat nebo smazat z tužky. Karta ukazuje i průběh.
- **Tužka**: rozpozná připojené tužky (i víc najednou), ukáže volné místo a knížky v tužce a spáruje je s knížkami ze všech katalogů, ať je zobrazený kterýkoli (aktuální, starší verze, neznámá, duplicita).
- **Nahrávání**: stáhne knížku (ověřenou přes SHA-256; v počítači ji nechá a smaže ji, až když ji 30 dní nepoužijete) a nahraje ji do tužky s kontrolou. Nahrávání jde postupně přes frontu, která vypadá jako balíček karet a rozloží se na seznam. Zatímco se jedna knížka nahrává do tužky, další se už stahuje. Co se nepovede, třeba kvůli uvolněnému kabelu, zůstane na obrazovce a jde to jedním kliknutím zkusit znovu.
- **Aktualizace a mazání**: aktualizace jedné knížky nebo všech najednou nahradí starší verzi v tužce, mazání se nejdřív zeptá. Každý soubor, který z tužky zmizí, se předtím uloží do ověřené zálohy v počítači. Jde to hned vrátit zpět nebo 30 dní obnovit z okna Zálohy.
- **Moje zvuky** (Windows a macOS): zvuk namluvíte mikrofonem nebo vyberete ze souboru a dáte ho na jednu ze samolepek REC301–REC408 nebo mezi MP3. Pro samolepku ho aplikace zesílí, převede a název uloží přímo do souboru; hotové MP3 jde mezi písničky tak, jak je, jen bez tagů a s krátkým názvem souboru. Na macOS potřebuje převod do MP3 [ffmpeg](https://ffmpeg.org/), na Windows není potřeba nic dalšího. Na Linuxu je stránka skrytá.
- **Filtry**: vyhledávání a klikací filtry na stránkách s knížkami.
- **Vysunutí**: tužku jde vysunout přímo v aplikaci (Windows a macOS).
- **Klávesnice**: všechno jde ovládat z klávesnice. Na macOS jsou obvyklé zkratky s ⌘ v horní liště.
- Rozhraní česky, anglicky a polsky a výběr katalogu: obojí jde nezávisle přepnout za běhu a aplikace si to pamatuje. S uloženými katalogy funguje i offline.

## Instalace

Windows 10 nebo 11, 64bitové. Z [posledního vydání](https://github.com/TomOndrej/PenShelf/releases/latest) stáhněte `TomOndrej.PenShelf-win-Setup.exe` a spusťte ho. Aplikace se nainstaluje jen pro aktuálního uživatele, bez práv správce, a .NET nepotřebuje.

Instalátor zatím není podepsaný, takže Windows můžou zobrazit okno „Systém Windows ochránil váš počítač“. Pokud jste ho stáhli z odkazu výše, zvolte **Další informace** a potom **Přesto spustit**.

Odinstalace je v Nastavení Windows > Aplikace. Vaše data včetně záloh knížek a zvuků z tužky zůstanou v `%LOCALAPPDATA%\PenShelf`; když už je nepotřebujete, složku smažte sami.

## Technologie

- .NET 11, [Avalonia](https://avaloniaui.net/) 12 (instalátor je pro Windows, na macOS a Linuxu se aplikace spouští ze zdrojového kódu), CommunityToolkit.Mvvm
- `src/PenShelf.Core`: logika nezávislá na UI (katalog a jeho kopie pro offline, rozpoznání tužky, párování, nahrávání, zálohy)
- `src/PenShelf.App`: rozhraní v Avalonii
- `tests/PenShelf.Core.Tests`: unit testy jádra
- `tests/PenShelf.App.UnitTests`: unit testy logiky aplikace
- `tests/PenShelf.App.UiTests`: klikací testy hlavního okna bez zobrazení (Avalonia.Headless)

## Spuštění

```
dotnet run --project src/PenShelf.App            # naposledy zvolený jazyk; první spuštění: jazyk systému, jinak angličtina
dotnet run --project src/PenShelf.App -- --lang cs  # jen pro toto spuštění
dotnet test                                       # všechny testy
```

Katalogy, obálky, stažené knížky a zálohy se ukládají do uživatelské složky s daty (`%LOCALAPPDATA%\PenShelf` ve Windows), takže aplikace funguje i offline. Proměnná `PENSHELF_CATALOG_URL` nahradí nabízené katalogy jediným z dané adresy.

## Diagnostika

Aplikace zapisuje log do `%LOCALAPPDATA%\PenShelf\logs`, na macOS do `~/Library/Application Support/PenShelf/logs` (denní soubory, uchovávají se týden; `--verbose` přidá ladicí zprávy). Nic z logu se nikam neodesílá. Tlačítko **Nahlásit problém** v panelu O aplikaci (otevře ho **?** v postranním panelu, na macOS nabídka aplikace) nebo okno, které se objeví po neočekávané chybě, umožní zkopírovat report (verze aplikace, systém, chyba a konec logu, se skrytou cestou k uživatelské složce) a otevřít předvyplněné [hlášení na GitHubu](https://github.com/TomOndrej/PenShelf/issues/new). Reporty o pádech se ukládají i jako `crash-*.txt` ve stejné složce.

Nainstalovaná aplikace se při spuštění zeptá GitHubu, jestli neexistuje novější verze. Stáhne a nainstaluje ji, až když kliknete na **Aktualizovat** a potvrdíte to. Panel O aplikaci ukazuje nainstalovanou verzi a umí aktualizace kdykoli zkontrolovat znovu.

## Přístupnost

PenShelf jde ovládat jen klávesnicí i s Narrátorem, ve vysokém kontrastu a s přiblížením až na 200 % (cíl: WCAG 2.2 AA / EN 301 549). Klávesové zkratky, známá omezení a pravidla pro přispěvatele jsou v [docs/accessibility.md](docs/accessibility.md) (anglicky).

## Licence

[MIT](LICENSE)
