# Feltárás – utak, gerincnyomok, közelítőnyomok, feltárt terület

Szálaló erdőben nincs vágásterület: a gép ugyanazokon az állandó nyomokon tér vissza. Az **Elemzés → Feltárás…** lap
a feltáróutakból kiindulva megtervezi ezt a nyomhálózatot, és pufferzónával megadja a feltárt területet.

![Három út, két gerincnyom, közelítőnyomok és a feltárt terület](images/feltaras.png)

## Használat

1. **Terület rajzolása:** kattints az erdőrész sarkaira, a végén duplán. Betöltött poligonréteg is választható.
2. **+ Új út:** kattints a két végpontra, majd **Lezárás**. A kattintás a közeli kész útra ugrik, így bárhol
   leágazhatsz. Fájlból betöltött utat a listában kell bejelölni.
3. **+ Új gerincnyom** (ha kell): kattints egy útra vagy gerincnyomra, majd a célpontra, végül **Lezárás**.
4. **Közelítőnyomok tervezése:** elkészül a nyomok rétege, a feltárt terület és az összesítés (%, ha, m/ha).

Más értékekkel újra megnyomva a gomb ugyanazokat a rétegeket frissíti. A **Feltárt terület** gomb új nyomok nélkül
számol, például ha csak az utak feltárására vagy kíváncsi.

| Mező | Alapérték | Jelentése |
|---|---|---|
| Gerincnyom esése | 20% | Legfeljebb ekkora. A vonal végig egyenletesen esik vagy emelkedik. |
| Behúzás | 20 m | Csörlőzés távolsága oldalanként. A nyomok nagyjából kétszer ilyen messze futnak. |
| Meredekség | 30% | Legfeljebb ekkora a nyom mentén. |
| Leghosszabb út | 400 m | A nyom végétől az útig vagy gerincnyomig, a nyomokon mérve. |

## Három szint

| Szint | Vonalvezetés | Mire való |
|---|---|---|
| Út | semleges vonal, ívekkel és útszabályokkal | elszállítás |
| Gerincnyom | semleges vonal, saját eséssel, ívek nélkül | az esésvonalban nem elérhető részek |
| Közelítőnyom | többnyire esésvonalban, változó eséssel | a terület feltárása |

A gerincnyom külön m/ha értéket kap, és a közelítőnyomok ugyanúgy indulnak belőle, mint az útból. Ha se közvetlenül,
se másik gerincnyomon át nem ér bejelölt útig, az összesítés kiírja. Mivel ferdén szeli a lejtőt, a terepen bevágást
igényelhet; a földmunkáját a program nem számolja.

## Hogyan tervez

- Minden cellából megkeresi az útig vezető legolcsóbb nyomot. A lejtőre keresztben haladás 5% keresztdőlésig ingyenes,
  15%-nál háromszoros költségű, ezért a nyomok többnyire esésvonalban futnak.
- Mindig azt a nyomot építi meg, amely a legtöbb új területet tárja fel a legkisebb átfedéssel.
- A behúzás háromszorosánál rövidebb nyomot, és amelynek sávja 60%-nál kevesebb új területet adna, elhagyja. Ezért
  maradnak kisebb feltáratlan foltok.

A 40 m körüli nyomtávolság, a 15% fölött esésvonalban vezetett nyom, az 5%-os keresztdőlés, a 20% körüli hosszesés és a 30–45%-os járhatósági
határ német nyelvű irányelvekből való ([FVA](https://www.fva-bw.de/fileadmin/publikationen/sonstiges/rlo_befahrung.pdf),
[Luxemburg](https://environnement.public.lu/dam-assets/documents/natur/forets/Circulaire-10-2013-Waldfeinerschliessung-annexe-signee.pdf),
[LWF](https://www.waldwissen.net/de/technik-und-planung/forsttechnik-und-holzernte/walderschliessung/merkblatt-feinerschliessung)),
keresési kivonat alapján. Magyar előírást nem találtunk: tervezés előtt ellenőrizd. A költségszorzók, a 400 m, a
háromszoros hossz és a 60% a program saját értékei.

## Próba a mesterséges dombos terepen

266 ha-os terület, 5 m-es cellák, jellemző lejtés 19%, három út (6,2 km, 23,4 m/ha). Megnyitható:
`Samples/Feltaras/feltaras.rfproj`.

Gerincnyom nélkül:

| Behúzás | Meredekség | Leghosszabb út | Feltárt | Nyom |
|---|---|---|---|---|
| 20 m | 30% | 400 m | 79,0% | 237 m/ha |
| 20 m | 30% | 600 m | 83,4% | 254 m/ha |
| 20 m | 30% | 800 m | 83,4% | 254 m/ha |
| 20 m | 20% | 600 m | 83,5% | 251 m/ha |
| 30 m | 30% | 600 m | 84,5% | 166 m/ha |
| 40 m | 30% | 600 m | 80,4% | 110 m/ha |

- 20 helyett 30 m behúzással harmadával kevesebb nyom ugyanakkora területet tár fel. Ezen a terepen ez volt a legjobb arány.
- 600 m fölött a hosszabb nyom már nem segített: ahol folt marad, oda új út kell.
- A 20%-os korlát alig változtatott, mert a terep nagy része nem meredekebb ennél.
- Egy számítás 1 másodpercen belül kész volt.

Két gerincnyommal (991 m 12,3%-os a dombtetőre, 563 m 7,1%-os a völgyfenékre; együtt 5,8 m/ha), 30%-os meredekséggel:

| Behúzás | Leghosszabb út | Feltárt | Változás | Nyom |
|---|---|---|---|---|
| 20 m | 400 m | 81,8% | +2,8 pont | 241 m/ha |
| 20 m | 600 m | 84,3% | +0,9 pont | 250 m/ha |
| 30 m | 600 m | 84,3% | −0,2 pont | 161 m/ha |
| 40 m | 600 m | 80,7% | +0,3 pont | 103 m/ha |

A gerincnyom a dombtetőt és a völgyfeneket elérhetővé tette, de az összes feltárt területet csak rövid megengedett
nyomhossznál növelte érezhetően. Ezen a szelíd terepen ezért ritkán kell; meredekebb terepen még nem próbáltuk.

### Mi volt kényelmetlen, és mi változott

| Tapasztalat | Változás |
|---|---|
| Kész útból csak a végén lehetett elágazni. | A kattintás az út bármely pontjára ráugrik. |
| Minden út két látható réteget és egy szelvényablakot adott. | A semleges vonal elrejtve marad, az út neve „Út 1”, „Út 2”, a szelvény a rétegmenüben van. |
| A puffer csak egy réteget kezelt, a zónákat párosával kellett egyesíteni. | A bejelölt utak és a nyomok együtt adják a feltárt területet. |
| Nem volt nyomtervező és feltártsági adat. | Egy gomb, az eredmény alatta látszik. |
| Az eltérő értékekkel próbálkozás rétegeket halmozott volna fel. | A meglévő rétegek frissülnek. |

## Korlátok

- Hosszú, távoli végpontok között a kétpontos útkeresés gyakran nem talál vonalat (a mostani próbán 3-ból 2 esetben).
  Rövidebb szakaszokkal, a kész út végéről vagy közepéből folytatva működött.
- Patakot, sziklát, talajt, védett foltot és meglévő nyomot nem ismer; ezeket a terepen kell ellenőrizni.
- Nem számol fordulósugárral a nyomok elágazásánál, és a nyom kissé kiléphet a területről.
- A meredekséget a rács lépésein ellenőrzi. Független, 10 m-es mérésben a legmeredekebb szakasz 30% helyett 32% volt.
- A leghosszabb útba a gerincnyomon megtett út nem számít bele.
- Méteres vetület és betöltött terepmodell kell hozzá.
