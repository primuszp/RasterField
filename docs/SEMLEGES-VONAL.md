# Semleges vonal – használat, módszer, korlátok

Az **Elemzés → Semleges vonal…** eszköz két módban dolgozik. Betöltött, méteres
terepmodell kell hozzá; a magasság a köbös B-spline felületről származik.

## Kezdőpontból

1. Add meg az előjeles meredekséget (pozitív: emelkedés) és a lépéshosszt, majd jelöld ki a kezdőpontot.
2. A program szaggatottan előrerajzolja a lehetséges semleges vonalakat, legfeljebb 200 lépésre.
   Kattints valamelyikre: a vonal odáig halad. A vonalvég közelében egy kattintás egy lépés.
3. A **Vissza** és az **Újra** egész kattintásokat von vissza, illetve ismétel meg.

### Fogók a vonal két végén

A munkavonal mindkét végén kör alakú fogó van. A zöld a növekvő vég; a fehér, kereszttel jelölt fogóra kattintva a vonal
onnan folytatódik. Ugyanezt teszi a **Folytatás a másik végén** gomb. A két pont között talált vonal is így toldható meg.

- A meredekség előjele a rajzolás idejére megfordul, a lezárt vonal viszont mindig az eredeti kezdőpont felől fut, az
  eredeti előjellel. Rajzolás közben a kis hossz-szelvény a másik vég felől indul.
- A **Vissza** előbb az új végen tett kattintásokat vonja vissza, majd visszalép az előző végre. A végváltásnak nincs **Újra** lépése.
- Kezdőpont kijelölésekor a kész semleges vonalak és nyomvonalak végei is fogók: így az új vonal, akár más
  meredekséggel, pontosan ott indul. A kész vonal közepére kattintva a pont ráugrik a vonalra, így bárhol leágazhatsz.

Az előrerajzolt vonal az első olyan szakasz előtt megáll, amely döntést kér: figyelmeztetés
(éles forduló, önmetszés, a megengedettnél nagyobb tereptől való eltérés) vagy hiányos terep.

## Két pont között

Add meg a legnagyobb megengedett meredekséget és hosszt, majd kattints az A és a B pontra.
Az eredmény egyetlen, egyenletes meredekségű vonal, amely pontosan a két pontban végződik.
Szükség esetén visszafordulókat tartalmaz; ezeket a program figyelmeztetésként megszámolja.
A kész vonal szüneteltetett próbavonal: lezárható vagy tovább szerkeszthető.

A hossz és a meredekség összetartozik: `L = (zB − zA) / g`. A légvonali meredekségnél
meredekebb vonal ezért nem létezik. A kereső (`NeutralConnector.Connect`) a megengedett
legnagyobb meredekségtől halad az enyhébbek felé. Egy próbameredekségnél a `k`-adik lépés
után elérhető pontok egyetlen szintvonalon vannak, ezért lépésenként, rétegről rétegre halad,
és a közeli pontokat összevonja. Végül a meredekséget úgy pontosítja, hogy a záró szakasz is
ugyanazzal a meredekséggel érje el a B pontot.

## Úttervezési szabályok és nyomvonal

Az **Úttervezési szabályok** rész a nyomvonal határértékeit tartalmazza. A tervezési sebesség kitölti
a mezőket, de mindegyik átírható; a 0 kikapcsolja az adott szabályt (0 ívsugárnál nyomvonal sem készül).

| Tervezési sebesség (km/h) | 30 | 40 | 50 | 60 | 70 | 80 | 100 |
|---|---|---|---|---|---|---|---|
| Legkisebb ívsugár (m) | 30 | 60 | 100 | 150 | 200 | 300 | 500 |
| Átmeneti ív paramétere (m) | 21 | 32 | 48 | 64 | 85 | 130 | 180 |
| Legnagyobb meredekség, külterület (%) | 11 | 10 | 9 | 8 | 7 | 6 | 5,5 |
| Legkisebb domború lekerekítő sugár (m) | 160 | 350 | 700 | 1200 | 2100 | 3500 | 8500 |
| Legkisebb homorú lekerekítő sugár (m) | 250 | 500 | 800 | 1100 | 1600 | 2300 | 3900 |

Forrás: Pécsi Tudományegyetem, [Vízszintes és magassági vonalvezetés](https://witch.mik.pte.hu/oktatas/Tanszeki_anyagok/Epitomernok_Tanszek/Lindenbach_Agnes/Kozlekedestervezes_2018/LA_3_ea_vonalvezet%e9s_2018tavasz_v4.pdf)
(2018), 9., 13., 22., 32. és 35. dia. Oktatási anyag, nem maga az előírás: tervezés előtt vesd össze az érvényes szabályozással.
Ugyaninnen való a 100 m alatti sugárnál előírt 30%-os meredekségcsökkentés (23. dia). A 0,5%-os legkisebb esés a
[BME gyakorlati segédletéből](https://witch.mik.pte.hu/oktatas/Tanszeki_anyagok/Epitomernok_Tanszek/Bonnyai%20Zsolt/Kozlekedestervezes/1.gyakorlat/utak_bzs_2f_140206.pdf) származik.
A 12 m-es visszaforduló-sugár és az 5 m-es bevágás vagy töltés a program saját kiinduló értéke.

**Két pont között** a keresés a szabályok szerint halad: a legnagyobb meredekségtől az enyhébbek felé megy, minden talált
vonalra nyomvonalat illeszt, és az első olyan meredekségnél áll meg, ahol minden szabály teljesül. A visszafordulókat
enyhébb terepre igyekszik tenni. Ha egyik vonal sem felel meg, azt adja, amelyik a legkevesebb helyen sért szabályt.
**Kezdőpontból** a vonalat te vezeted; a nyomvonal és az ellenőrzés a lezáráskor készül el.

A nyomvonal (`RoadCurve.Create`) egyenesekből, klotoidokból és körívekből áll. Előbb kevés, hosszú szárat illeszt a
semleges vonalra, hogy a sarkokban elférjenek az ívek. A 90°-nál élesebb fordulókba, és ahová nem fér ív, külön kanyart
tesz, amelynek hossza közel azonos a kiváltott vonaléval. A kezdő- és végpont pontosan megmarad.

A pályaszint egyenletes, amíg a meredekség a 100 m-nél kisebb sugarú ívekben is megengedett. Ha nem, ezek az ívek
(átmeneti ívükkel együtt) a csökkentett meredekséget kapják, a köztük lévő szakaszok pedig annyival meredekebbek, hogy a
végpont magassága kijöjjön. A váltásokat az íveken kívül függőleges lekerekítő ív köti össze. Ha két ilyen ív között
nem fér el két lekerekítés, a köztük lévő szakasz is enyhe marad. Ha a többi szakasz így a legnagyobb meredekség fölé
kerülne, a pályaszint egyenletes marad, és a program jelzi a szabálysértést.

A hossz-szelvény felsorolja, hol, mennyivel és melyik szabály nem teljesül; ezek a helyek a nyomvonal rétegén pontként is
megjelennek. Más határértékekkel a semleges vonal rétegmenüjéből (**Ívek és visszafordulók…**) készíthető új nyomvonal, a
meglévőé a réteg paramétereinél módosítható.

### Földtömeg

A hossz-szelvény alatt a bevágás és a töltés köbmétere és a kettő egyenlege (felesleg vagy hiány) is megjelenik. A
számítás a **koronaszélességet** és a két **rézsűhajlást** (1 : n) használja; 0 koronaszélességnél elmarad, 0 rézsűnél
függőleges falat feltételez. A 8 m és az 1 : 1,5 a program saját kiinduló értéke, nem előírás.

A program legfeljebb 5 méterenként keresztszelvényt vesz fel (`RoadEarthwork.Measure`): vízszintes korona, majd rézsű a
terepig. Két szomszédos szelvény átlagterületét szorozza a köztük lévő hosszal, ívben a külső oldalt hosszabb, a belsőt
rövidebb úton számolva. Az eredményt teszt veti össze cellánkénti összegzéssel; az eltérés 2% alatt van.

- A köbméter tömör, helyszíni térfogat: lazulással, tömörödéssel, humuszréteggel, pályaszerkezettel és árokkal nem számol.
- A rézsűt legfeljebb 50 m-ig követi. Ha addig nem éri el a terepet, vagy hiányzik a terepadat, kiírja, hány méteren
  kevesebb a számított földtömeg a valósnál.
- Ha egy visszaforduló két szára közelebb van, mint a rézsűik, a közös földet kétszer számolja.

Az útvonalkeresés a földmunkát is figyeli:

- Az azonos meredekségnél talált utak közül először a legkevesebb szabálysértés, utána a legkevesebb bevágás és töltés
  összege dönt. 0 koronaszélességnél a legnagyobb magasságkülönbség és a hossz alapján választ.
- A nyomvonal pályaszintje kissé eltér az egyenletes esésű semleges vonalétól. Ezért a program a vonalat oldalra tolja
  oda, ahol a terep magassága a pályaszinttel egyezik, és újra illeszti az íveket. Ezt csak akkor tartja meg, ha az út
  közelebb kerül a terephez, és nem sért több vagy más szabályt. Ez a **Kezdőpontból** vezetett vonalra is érvényes.
- Mérés ugyanazzal a 12 pontpárral (10 talált út): a földmunka összesen 3%-kal csökkent 11%-os, 4%-kal 8%-os és 13%-kal
  7%-os legnagyobb meredekségnél. A legnagyobb csökkenés egy úton 51% volt, és egyik út sem sért új szabályt.
- Nem keres enyhébb, hosszabb utat csak a földmunka miatt, és nem törekszik arra, hogy a bevágás és a töltés egyenlő legyen.

## Rögzítés és hossz-szelvény

A **Lezárás** gomb új vektorrétegként rögzíti a vonalat, és megnyitja a hossz-szelvényt a terep és a
pályaszint görbéjével, CSV-exporttal. Később a réteg menüjéből (**Hossz-szelvény…**) is elérhető.

## Pufferzónák

A vonalréteg menüjéből vagy az **Elemzés** menüből:

- **Pufferzóna…:** a réteg összes vonala köré, mindkét oldalon a megadott távolságig, lekerekített végekkel. Az
  átfedések egy területté olvadnak. A távolság a réteg paramétereinél utólag módosítható.
- **Zónák összevetése…:** két zónaréteg uniója, metszete vagy különbsége (A − B) új rétegként. Bármely poligonréteg
  használható, a GeoJSON-ból betöltött lyukakkal együtt.
- **Az aktív raszter zónastatisztikája…:** a zónán belüli cellák értékei; a zóna területe a poligon attribútuma.

A zóna a saját geometriáját tárolja: a forrásvonal törlése után is megmarad, de a vonal későbbi módosítását nem követi.
Az .erv formátum nem ismer lyukat, ezért a program a lyukat egy vékony vágással köti a külső határhoz; ez a területet nem
változtatja meg, de a térképen vonalként látszik. A számítás a NetTopologySuite könyvtárral készül.

## Korlátok

- A keresés véges: ha nincs találat, az nem bizonyítja, hogy nincs ilyen vonal. A legrövidebb
  *talált* vonalat adja, nem igazolt optimumot.
- A nyomvonalnak legfeljebb kétféle meredeksége van: egy a kis sugarú íveké, egy a többi szakaszé. A semleges vonal
  maga egyenletes esésű, ezért a kettő szintje kissé eltér; ezt az eltérést a bevágás vagy töltés tartalmazza.
- Nem számol túlemeléssel, ívbeli szélesítéssel és látótávolsággal. A visszafordulónál közel futó
  két szár ütközését csak a tengelyek metszéseként veszi észre.
- Mérés a mesterséges dombos terepen, 12 pontpárral, legfeljebb 8 km-es vonallal: 10 esetben talált utat. 30 km/h-s
  szabályokkal ebből 9 mindent betartott, 0,4–3,5 m legnagyobb bevágással vagy töltéssel; a tizediknél a két pont
  közti esés eleve kisebb volt a legkisebb megengedettnél. A keresés legfeljebb 5 másodpercig tartott.
- Ugyanezekkel a pontpárokkal, 6–8%-os legnagyobb meredekségnél a kanyarok külön esése 11 esetben lépett életbe. A
  nyomvonal ilyenkor 13–27%-kal rövidebb lett az egyenletes esésűnél, és minden szabály teljesült.
- Nagy lépéshossznál a terep két töréspont között jobban eltérhet a pályaszinttől. Mérés egy mesterséges,
  dombos, 5 m-es terepen: 20 m-es lépésnél legfeljebb 0,2 m, 100 m-esnél 2–3 m.
- A mérésben a kétpontos keresés 0,4–4,5 km-es vonalakra többnyire 5 másodpercen belül végzett (20–100 m-es lépés).
  Sikertelen keresés ennél tovább, 10 másodpercnél is tovább tarthat; az Esc megszakítja.

További részletek: [interaktív terv](SEMLEGES-VONAL-INTERAKTIV-TERV.md). A korábbi, a felületről már nem
elérhető algoritmusok (`NeutralLineTracer.Trace`, `FindRoute`) régi projektek újraszámolásához maradtak meg:
[kétpontos leírás](SEMLEGES-VONAL-KETPONT.md), [összehasonlítás](SEMLEGES-VONAL-FRD-OSSZEVETES.md).
Az alábbi leírás a korábbi kétágú követőre vonatkozik.

## Modell és pontosság

A követés a cellaközéppontokból képzett, **bilineáris felületen** történik.
A megjelenítési Bézier-simítás ezt nem módosítja. A hossz vízszintes, halmozott
vonalhossz: `z(s) = z0 + (esés / 100) * s`.

A gradiensből kapott két egységirány előrejelzi a következő pontot. A korrektor
vízszintes lépéshosszú körön keresi az előírt magasságot. Ha a helyi korrekció nem
ad használható lépést, több körmetszést keres, és az érkező haladási irányhoz
legközelebbi, ellenőrzött folytatást választja. A kezdeti két irányt külön tartja.
Sikeres lépés után növeli, sikertelennél felezi a lépéshosszt. A cellahatáron külön
kiszámított törésponttal folytatja a vonalat; utólagos simító görbét nem illeszt.
A körkeresés véges szögfelosztású, így a leállás nem bizonyítja, hogy nincs más
lehetséges folytatás. A módszer részletes összehasonlítása:
[Forest Road Designer és RasterField](SEMLEGES-VONAL-FRD-OSSZEVETES.md).

Az ellenőrzés minden szakaszt feloszt az érintett bilineáris foltok határainál.
Egy folton belül az egyenes szakasz magassága másodfokú függvény. A szélsőérték
és a végponti deriváltak alapján a teljes szakasz magassági hibája és helyi
eséshibája ellenőrizhető; a végpontok megfelelő átlagos esése önmagában nem elég.
A diagram a folthatároknál és köztes pontokban újramintavételezett terepet mutatja.
A magassági tűrés numerikus követési tűrés, nem a bemeneti terep mérési pontossága.

## Korlátok és leállás

- Betöltött, méteres vízszintes koordinátájú terepmodell szükséges. Streamelt
  raszterből előbb kisebb területet kell kivágni. Földrajzi fokkoordinátákat és
  ismert nem méteres magassági egységet a felület elutasít. Hiányzó magassági
  egységnél métert feltételez; ezt a panel jelzi. Az egység nélküli EOV vízszintes
  koordinátáit méterként értelmezi.
- Mind a négy interpolációs saroknak érvényesnek kell lennie. Nincs NoData-áthidalás
  vagy a cellaközéppontok tartományán túli extrapoláció.
- Az előírt esésnél kisebb gradiensnél megáll. Sík területen 0%-hoz sem választ
  önkényes kezdőirányt. A 0%-os követés nem sík területen szintvonalkövetés.
- A terep esésével azonos előírt esésnél a két ág egybeeshet.
- Tűréshatár vagy az ágankénti 50 000 lépéses erőforráskorlát miatt rövidebb vonal
  is keletkezhet. A leállási ok külön megjelenik; ez nem bizonyítja, hogy más
  útvonalon nincs megoldás.
- A számítás megszakítható. Új kattintás megszakítja a folyamatban lévő keresést.
- A **Két pont között** mód két rögzített végpont összekötését keresi.
  [Használat, matematikai feltételek és ellenőrzés](SEMLEGES-VONAL-KETPONT.md).
  Közúti ívsugár-korlátot egyik mód sem érvényesít.

## Ellenőrzés

Az automatizált tesztek analitikus síklejtőn ellenőrzik a két ág végpontját,
a pozitív, negatív és nulla esést, az elforgatott/nem négyzetes cellákat,
a görbült felület sűrű független mintavételét, a NoData-korlátot, a megszakítást
és a lépésszámkorlátot. A felületi integrációs teszt a két réteget és a célprofilt,
a projektből újraszámolt koordinátákat és az ERV export visszaolvasását is vizsgálja.

A natív macOS felületen kipróbált esetek: 12,5%-os analitikus síklejtőn +5%-os,
30 m-es kétágú vonal; a repó `P_00_01.ers` mintáján +0,2%-os, 10 000 m-es ágak.
A javított változat első ágának kijelzett legnagyobb hibája 0,0012 m és
0,0007 százalékpont volt (kezdőpont közelítőleg E=532263,785; N=229342,899).
