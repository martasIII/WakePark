# ADR 0016 — Export vydaných daňových dokladů pro účetní

**Stav:** Přijato · 14. 12. 2026

## Kontext

Majitel posílá účetní každý měsíc doklady, a to i ty mimo e-shop. Doklady e-shopu
(`FV_E_…`) dnes existují jen jako data v `billing.invoices`. PDF se vyrábí jen ve chvíli,
kdy jde zákazníkovi jako příloha e-mailu. Z backoffice je nejde stáhnout.

## Rozhodnutí

- **Backoffice → Objednávky → „Export dokladů“.** Otevře se dialog s obdobím od–do,
  předvyplněným minulým měsícem v čase areálu. Tlačítko „Stáhnout ZIP“ je obyčejný
  odkaz na `GET /api/v1/billing/admin/invoices/export?from=…&to=…`.
- **Období podle DUZP**, obě meze včetně. Podle DUZP se doklad hlásí v přiznání k DPH.
  Nejdelší období je rok, jinak 422 (stejně jako konec období před začátkem).
- **ZIP `doklady-2026-11.zip`** (u jiného než celého měsíce `doklady-od_do.zip`) obsahuje:
  - `doklad-FV_E_2026-000098.pdf` pro každý doklad,
  - `prehled.csv` pro účetní:
    - číslo, datum vystavení, DUZP, VS, odběratel, IČO, DIČ a měna,
    - základ a DPH po sazbách (sloupce jen pro sazby, které v období jsou), celkem,
    - na konci řádek se součtem,
    - středníky, desetinná čárka, UTF-8 s BOM, takže ho český Excel otevře dvojklikem,
    - hodnota začínající `=`, `+`, `-` nebo `@` dostane apostrof (ochrana proti CSV injection).
- **PDF je stejné jako v e-mailu.** Billing definuje port `IInvoicePdfRenderer` ve svém
  kontraktu a modul Notifications ho implementuje stávajícím QuestPDF rendererem. Billing
  na Notifications nezávisí, Notifications závisí na kontraktu Billingu jako dosud.
- **PDF se neukládá, vyrábí se znovu z dokladu.** Doklad je neměnný: prodávající,
  kupující i řádky jsou zamrazené.
- **Oprávnění `invoices.export`** má jen role Admin (majitel a Dan).

## Důsledky

- Měsíční export jsou dva kliky. Ostatní doklady (iDoklad apod.) přikládá majitel k exportu sám.
- Když se později změní šablona PDF (logo, rozložení), starý doklad se v exportu vykreslí
  novou šablonou. Údaje na dokladu zůstanou stejné.
- ZIP se skládá v paměti. Na měsíc (desítky až stovky dokladů) to stačí, roční export
  může trvat desítky sekund.
- Dobropisy systém zatím nemá. Až přibudou, export je musí obsahovat taky.
