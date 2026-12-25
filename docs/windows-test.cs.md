# Zkouška upravené verze na Windows

Tohle je upravená verze projektu [PenShelf](https://github.com/TomOndrej/PenShelf), jehož autorem je Tomas Ondrej. Má nový vzhled a stránku **Moje zvuky** pro samolepky a vlastní MP3.

Automatické testy na Windows prošly. **Se skutečnou tužkou, mikrofonem a reproduktory ji ale na Windows ještě nikdo nezkoušel**, a právě to je potřeba.

## Než začnete

- Windows 10 nebo 11 (64bitové), [Git](https://git-scm.com/downloads/win) a [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0).
- Z tužky si pro jistotu zkopírujte do počítače složku `Rec` a svoje MP3. Aplikace si před mazáním a přepsáním dělá zálohy sama, ale tohle je zkušební verze.
- Máte nainstalovaný původní PenShelf? Zavřete ho. Obě verze mají společnou složku s daty a zálohami.

## Spuštění

```
git clone -b windows-test https://github.com/InjectorMan/PenShelf.git
cd PenShelf
dotnet run --project src/PenShelf.App -c Release
```

Už ji máte z dřívějška? Zavřete aplikaci, ve složce `PenShelf` spusťte `git pull` a pak znovu poslední příkaz.

## Co je nového od 25. prosince

- Co se nepovede, zůstane na obrazovce s tlačítkem **Zkusit znovu**. **Vrátit zpět** vrátí celou změnu najednou.
- Během nahrávání jedné knížky se už stahuje další.
- Před zavřením se aplikace zeptá, pokud by se něco ztratilo, a pamatuje si zvětšení okna.
- Spousta oprav, hlavně kolem odpojení tužky a toho, aby se neztratila stará verze knížky ani nahrávka.

## Co vyzkoušet

Zvuky na samolepky potřebují nahrávací samolepky REC301 až REC408. Bez nich vyzkoušejte aspoň MP3, ty tužka přehrává zapínacím tlačítkem.

- [ ] **Tužka:** po připojení se ukáže vlevo dole a na stránce V tužce jsou její knížky.
- [ ] **Mikrofon:** v Mých zvucích klikněte na volnou samolepku a něco namluvte. Ukazatel hlasitosti se má hýbat.
- [ ] **Přehrání v počítači:** nahrávka je slyšet celá, bez praskání a useknutého konce.
- [ ] **Samolepka:** nahrajte zvuk do tužky, odpojte ji a ťukněte na samolepku.
- [ ] **MP3:** přidejte nahrávku mezi MP3 a pusťte ji tužkou. Konec nesmí chybět.
- [ ] **Soubor z telefonu:** přidejte nahrávku ve formátu M4A nebo MP3, třeba přetažením.
- [ ] **Odpojený mikrofon:** máte-li mikrofon nebo sluchátka do USB, odpojte je uprostřed nahrávání. Aplikace nesmí spadnout.
- [ ] **Vysunutí:** vysuňte tužku tlačítkem v aplikaci nebo Ctrl+E. Sledujte, jestli ji Windows hned nepřipojí zpátky.
- [ ] **Zálohy:** smažte zkušební zvuk, zavřete a znovu spusťte aplikaci a zvuk obnovte ze Záloh (Ctrl+B).
- [ ] **Vrátit zpět:** aktualizujte nebo smažte knížku a hned klikněte na Vrátit zpět. V tužce má být to, co předtím.
- [ ] **Zavření během nahrávání:** pusťte nahrávání knížky a zavřete okno. Aplikace se má zeptat a tužku nechat v pořádku.
- [ ] **Vytažená tužka (jen když vám to nevadí):** vytáhněte ji uprostřed nahrávání knížky, zase ji připojte a klikněte na Zkusit znovu. Zvuky z tužky mějte předtím zkopírované v počítači.
- [ ] **Druhé spuštění:** když aplikace běží, otevřete `src\PenShelf.App\bin\Release\net11.0\PenShelf.exe`. Nemá se otevřít nové okno, jen se ukáže to první.

Pokud máte chuť zkoušet dál: text ve Windows zvětšený na 200 %, vysoký kontrast a ovládání jen z klávesnice. Zkratky jsou v [accessibility.md](accessibility.md).

## Když něco nefunguje

Napište Prokopovi, co jste dělali, co se stalo a jakou máte verzi Windows. Pomůže i dnešní soubor ze složky `%LOCALAPPDATA%\PenShelf\logs`. Než ho pošlete, projděte ho, mohou v něm být názvy souborů.

Tlačítko **Nahlásit problém** v aplikaci teď prosím nepoužívejte. Vede k autorovi původního projektu a ten za tyhle úpravy nemůže.

## Když si chcete něco upravit

Klidně cokoli, licence je MIT. Architektura a pravidla projektu jsou v [CLAUDE.md](../CLAUDE.md), zásady pro ovládací prvky v [accessibility.md](accessibility.md). Testy pustíte příkazem `dotnet test -c Release`. Před sestavením a testy běžící aplikaci zavřete, jinak budou soubory zamčené.

Úpravu pošlete jako pull request. **Pozor na cíl:** GitHub nejspíš nabídne původní projekt, přepněte ho na `InjectorMan/PenShelf` a větev `windows-test`.
