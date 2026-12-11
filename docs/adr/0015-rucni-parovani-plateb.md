# ADR 0015 — Ruční párování a vyřazení plateb e-shopu

**Stav:** Přijato · 11. 12. 2026

## Kontext

Zákazník zaplatil objednávku 261027 (1 990 Kč) přes Wise. Wise poslal **VS 0** a číslo
objednávky jen do zprávy pro příjemce. Synchronizace s Fio (ADR 0010) páruje jen podle VS,
takže platbu vyhodnotila jako „mimo e-shop“ (`Ignored`) a zapomněla plátce i zprávu.
Objednávka zůstala nezaplacená a zákazník nedostal poukaz.

Ruční zásah přes SQL nestačí. Obešel by doménovou událost `OrderPaid`, takže by se
nevystavil daňový doklad, nevznikly by poukazy a neodešel by e-mail.

V seznamu „Platby k ručnímu vyřízení“ navíc visí testovací platba 1 Kč, kterou nejde odstranit.

## Rozhodnutí

- **Párovat se začíná od objednávky.** V detailu nezaplacené objednávky je tlačítko
  „Najít platbu“. Nabídne platby, které:
  - jsou nespárované (`Unmatched`) nebo vyřazené (`Ignored`),
  - mají **přesně stejnou částku a měnu**,
  - byly zaúčtované nejdřív den před objednávkou (rezerva kvůli půlnoci).

  Platbu s jinou částkou spárovat nejde (422). Na přeplatky a nedoplatky tahle funkce není.
- **Platba se zpracuje stejně jako při automatickém párování.** Společná je
  `OrderSettlement.PayAsync`: `Order.MarkPaid`, pak daňový doklad z gapless řady (DUZP = den
  připsání platby), pak `OrderPaid`, pak poukazy a e-mail s PDF. Vše proběhne v jedné
  transakci, jako u synchronizace.
- **Kdo a kdy platbu spároval** se zapíše do poznámky pohybu: „Ručně spárováno (jméno).“
- **„Vyřadit“** u platby k ručnímu vyřízení. Slouží pro testy a platby vrácené na účet.
  - Platba přejde do stavu `Ignored`.
  - Plátce, účet a zpráva se zapomenou, stejně jako u ostatních plateb mimo e-shop.
  - Vyřazenou platbu jde později pořád spárovat z detailu objednávky.
- **Oprávnění `payments.match`** dostane jen role Admin (majitel a Dan). Platí pro
  kandidáty, párování i vyřazení. Pouhé čtení objednávek (`orders.read`) nestačí, protože
  akce vystaví doklad a nejde vrátit. Seeder ho při startu přidá i existující roli Admin.
- **Plátce u vyřazených plateb se dál neukládá.** Tím zůstává zachovaná minimalizace dat
  z ADR 0010. V detailu se proto ukáže jen částka, datum a VS. Admin platbu ověří podle
  výpisu v bankovnictví.

## Důsledky

- Zaplatit objednávku bez správného VS jde z backoffice dvěma kliky a potvrzením.
- Uniklá platba se pozná jen podle reklamace zákazníka nebo výpisu z banky, BO na ni
  sám neupozorní.
  - Možné zlepšení: když VS chybí a zpráva obsahuje číslo objednávky, poslat platbu do
    `Unmatched` místo `Ignored`. Zatím se nedělá.
- Omyl při ručním spárování nejde v BO vrátit (doklad už je vystavený). Řeší se dobropisem
  mimo systém, stejně jako u automatického párování.
