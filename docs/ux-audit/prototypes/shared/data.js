/* Synthetic Russian PTO dataset for DocSet H.2 Interactive Prototypes.
   100% synthetic data: zero PII, zero legacy/Golden Case records. */
window.DOCSET_DATA = {
  workspace: {
    root: "C:\\DocSetWorkspaces\\Stroyka-2026",
    activeConstructionId: "site-1",
    activeObjectId: "obj-1",
    constructions: [
      {
        id: "site-1",
        name: "ЖК «Горизонт» (синтетический)",
        objects: [
          {
            id: "obj-1",
            name: "Корпус 2 · Подрядчик «МонтажИнжиниринг»",
            officialName: "Многоквартирный жилой дом № 2 со встроенно-пристроенными помещениями",
            address: "г. Северный, ул. Проектная, д. 14, корп. 2",
            folder: "ЖК_Горизонт\\Корпус_2_ОВ_ВК",
            actsCount: 8,
            materialsCount: 5,
            defaultSuffix: "ВК",
            defaultCopies: 3,
            registryThreshold: 5
          },
          {
            id: "obj-2",
            name: "Корпус 1 · Общестроительные работы",
            officialName: "Многоквартирный жилой дом № 1",
            address: "г. Северный, ул. Проектная, д. 14, корп. 1",
            folder: "ЖК_Горизонт\\Корпус_1_КЖ",
            actsCount: 34,
            materialsCount: 18,
            defaultSuffix: "КЖ",
            defaultCopies: 3,
            registryThreshold: 5
          }
        ]
      },
      {
        id: "site-2",
        name: "Школа на 825 мест · Восточный мкр.",
        objects: [
          {
            id: "obj-3",
            name: "Наружные сети водоснабжения",
            officialName: "Общеобразовательная школа на 825 мест, наружные инженерные сети",
            address: "г. Северный, Восточный мкр., уч. 7",
            folder: "Школа_825\\НВК",
            actsCount: 12,
            materialsCount: 7,
            defaultSuffix: "НВК",
            defaultCopies: 4,
            registryThreshold: 5
          }
        ]
      }
    ]
  },

  organizations: [
    {
      id: "org-1",
      name: "АО «СтройЗаказчик-Север»",
      role: "Застройщик / заказчик",
      requisites: "ОГРН 1120000001001, ИНН 7700001001, 101000, г. Северный, пр. Центральный, д. 10; СРО-С-001-01012020",
      origin: "Общая библиотека"
    },
    {
      id: "org-2",
      name: "ООО «МонтажИнжиниринг»",
      role: "Лицо, осуществляющее строительство",
      requisites: "ОГРН 1150000002002, ИНН 7700002002, 101000, г. Северный, ул. Заводская, д. 5; СРО-С-042-15032021",
      origin: "Общая библиотека"
    },
    {
      id: "org-3",
      name: "ООО «ПроектБюро-М»",
      role: "Проектировщик",
      requisites: "ОГРН 1100000003003, ИНН 7700003003, 101000, г. Северный, ул. Архитекторов, д. 3; СРО-П-018-20062019",
      origin: "Общая библиотека"
    },
    {
      id: "org-4",
      name: "ООО «ТеплоСтройСервис»",
      role: "Субподрядчик",
      requisites: "ОГРН 1190000004004, ИНН 7700004004, 101000, г. Северный, ш. Промышленное, д. 22",
      origin: "Только этот объект"
    }
  ],

  signatoryRoles: [
    { key: "CustomerSupervisor", label: "Представитель СК заказчика (ТНЗ)", required: true },
    { key: "GeneralContractor", label: "Представитель лица, осуществляющего строительство (Г)", required: true },
    { key: "GeneralContractorSupervisor", label: "Представитель СК генподрядчика (ТНГ)", required: true },
    { key: "Designer", label: "Представитель проектировщика / авторский надзор (Пр)", required: false },
    { key: "Contractor", label: "Представитель лица, выполнившего работы (Пд)", required: false },
    { key: "Other1", label: "Иное лицо 1 (И1)", required: false }
  ],

  people: [
    {
      id: "p-1",
      fullName: "Смирнов Андрей Петрович",
      nrs: "С-77-104215 от 12.04.2022",
      orgId: "org-1",
      orgName: "АО «СтройЗаказчик-Север»",
      position: "Ведущий инженер строительного контроля",
      authority: "Приказ № 14-СК от 10.01.2026",
      rolesHint: ["CustomerSupervisor"],
      validFrom: "10.01.2026",
      validTo: "31.12.2026",
      origin: "Общая библиотека"
    },
    {
      id: "p-2",
      fullName: "Волков Дмитрий Игоревич",
      nrs: "С-77-208910 от 05.09.2021",
      orgId: "org-2",
      orgName: "ООО «МонтажИнжиниринг»",
      position: "Начальник участка ОВ и ВК",
      authority: "Приказ № 08/26 от 15.01.2026",
      rolesHint: ["GeneralContractor", "Contractor"],
      validFrom: "15.01.2026",
      validTo: "31.12.2026",
      origin: "Общая библиотека"
    },
    {
      id: "p-3",
      fullName: "Ковалёва Елена Сергеевна",
      nrs: "С-77-319044 от 18.02.2023",
      orgId: "org-2",
      orgName: "ООО «МонтажИнжиниринг»",
      position: "Инженер строительного контроля",
      authority: "Приказ № 09/26 от 15.01.2026",
      rolesHint: ["GeneralContractorSupervisor"],
      validFrom: "15.01.2026",
      validTo: "31.12.2026",
      origin: "Общая библиотека"
    },
    {
      id: "p-4",
      fullName: "Морозов Виктор Николаевич",
      nrs: "П-77-088120 от 21.11.2020",
      orgId: "org-3",
      orgName: "ООО «ПроектБюро-М»",
      position: "Главный инженер проекта",
      authority: "Приказ № 45-АН от 01.02.2026",
      rolesHint: ["Designer"],
      validFrom: "01.02.2026",
      validTo: "31.10.2026",
      origin: "Общая библиотека"
    },
    {
      id: "p-5",
      fullName: "Орлов Сергей Викторович",
      nrs: "С-77-401190 от 03.06.2024",
      orgId: "org-4",
      orgName: "ООО «ТеплоСтройСервис»",
      position: "Производитель работ",
      authority: "Приказ № 3-П от 01.03.2026",
      rolesHint: ["Contractor", "Other1"],
      validFrom: "01.03.2026",
      validTo: "31.12.2026",
      origin: "Только этот объект"
    }
  ],

  designDocs: [
    {
      id: "rd-1",
      code: "26/02-К2-ВК1",
      section: "Внутреннее водоснабжение и водоотведение. Техническое подполье",
      sheets: "л. 4–12",
      revision: "Изм. 1",
      date: "18.08.2026",
      state: "действует",
      org: "ООО «ПроектБюро-М», ГИП Морозов В.Н.",
      file: "26-02-К2-ВК1_Изм1.pdf",
      fileState: "Проверен",
      actsCount: 5
    },
    {
      id: "rd-2",
      code: "26/02-К2-ВК2",
      section: "Стояки хозяйственно-питьевого водоснабжения. Секции 1–2",
      sheets: "л. 13–24",
      revision: "Изм. 0",
      date: "02.09.2026",
      state: "действует",
      org: "ООО «ПроектБюро-М», ГИП Морозов В.Н.",
      file: "26-02-К2-ВК2.pdf",
      fileState: "Проверен",
      actsCount: 3
    },
    {
      id: "rd-3",
      code: "26/02-К2-ОВ1",
      section: "Система отопления. Магистрали подвала и ИТП",
      sheets: "л. 1–18",
      revision: "Изм. 2",
      date: "14.09.2026",
      state: "действует",
      org: "ООО «ПроектБюро-М», ГИП Морозов В.Н.",
      file: "26-02-К2-ОВ1_Изм2.pdf",
      fileState: "Проверен",
      actsCount: 2
    },
    {
      id: "rd-4",
      code: "26/02-К2-ВК1",
      section: "Внутреннее водоснабжение и водоотведение. Техническое подполье",
      sheets: "л. 4–11",
      revision: "Изм. 0",
      date: "10.06.2026",
      state: "заменена новой редакцией",
      org: "ООО «ПроектБюро-М», ГИП Морозов В.Н.",
      file: "26-02-К2-ВК1_Изм0.pdf",
      fileState: "Проверен",
      actsCount: 0
    }
  ],

  normatives: [
    { id: "ntd-1", code: "СП 73.13330.2016", title: "Внутренние санитарно-технические системы зданий", status: "действует" },
    { id: "ntd-2", code: "СП 30.13330.2020", title: "Внутренний водопровод и канализация зданий", status: "действует" },
    { id: "ntd-3", code: "СП 60.13330.2020", title: "Отопление, вентиляция и кондиционирование воздуха", status: "действует" },
    { id: "ntd-4", code: "СП 61.13330.2012", title: "Тепловая изоляция оборудования и трубопроводов", status: "действует" },
    { id: "ntd-5", code: "СП 48.13330.2019", title: "Организация строительства", status: "действует" },
    { id: "ntd-6", code: "ГОСТ 3262-75", title: "Трубы стальные водогазопроводные. Технические условия", status: "действует" }
  ],

  schemes: [
    { id: "sch-1", kind: "Исполнительная схема", number: "ИС-ВК-01", title: "Магистрали ХВС и ГВС в техническом подполье · оси 1–4 / А–В", date: "10.10.2026", sheets: 1, issuer: "ООО «МонтажИнжиниринг»", file: "ИС-ВК-01.pdf", fileState: "Проверен", actIds: ["act-1", "act-2"] },
    { id: "sch-2", kind: "Исполнительная схема", number: "ИС-ВК-02", title: "Узел ввода и водомерный узел в осях 1–2 / А–Б", date: "10.10.2026", sheets: 2, issuer: "ООО «МонтажИнжиниринг»", file: "ИС-ВК-02.pdf", fileState: "Проверен", actIds: ["act-1"] },
    { id: "sch-3", kind: "Исполнительная схема", number: "ИС-ВК-03", title: "Стояки ХВС/ГВС секции 1 (отм. +0.000…+18.600)", date: "14.10.2026", sheets: 2, issuer: "ООО «МонтажИнжиниринг»", file: "ИС-ВК-03.pdf", fileState: "Проверен", actIds: ["act-3"] },
    { id: "sch-4", kind: "Исполнительная схема", number: "ИС-ВК-04", title: "Крепления и неподвижные опоры магистралей подвала", date: "10.10.2026", sheets: 1, issuer: "ООО «МонтажИнжиниринг»", file: "ИС-ВК-04.pdf", fileState: "Проверен", actIds: ["act-1"] },
    { id: "sch-5", kind: "Исполнительная схема", number: "ИС-ВК-05", title: "Тепловая изоляция трубопроводов ГВС в техподполье", date: "16.10.2026", sheets: 1, issuer: "ООО «МонтажИнжиниринг»", file: "ИС-ВК-05.pdf", fileState: "Проверен", actIds: ["act-4"] },
    { id: "sch-6", kind: "Исполнительная схема", number: "ИС-ОВ-01", title: "Разводка магистралей отопления в подвале · оси 1–6", date: "20.10.2026", sheets: 2, issuer: "ООО «ТеплоСтройСервис»", file: "ИС-ОВ-01.pdf", fileState: "Не прикреплён", actIds: ["act-6"] },
    { id: "sch-7", kind: "Протокол испытаний", number: "ГИ-ВК-01", title: "Акт гидростатического испытания трубопроводов ХВС и ГВС (0,9 МПа)", date: "11.10.2026", sheets: 1, issuer: "ООО «МонтажИнжиниринг»", file: "ГИ-ВК-01.pdf", fileState: "Проверен", actIds: ["act-1", "act-2"] },
    { id: "sch-8", kind: "Протокол испытаний", number: "ГИ-ВК-02", title: "Протокол промывки и дезинфекции трубопроводов ХВС секции 1", date: "15.10.2026", sheets: 2, issuer: "ИЛ «СеверТест»", file: "ГИ-ВК-02.pdf", fileState: "Проверен", actIds: ["act-1", "act-3"] },
    { id: "sch-9", kind: "Исполнительная схема", number: "ИС-ВК-06", title: "Компенсаторы и воздушники магистралей техподполья", date: "11.10.2026", sheets: 1, issuer: "ООО «МонтажИнжиниринг»", file: "ИС-ВК-06.pdf", fileState: "Проверен", actIds: ["act-1"] },
    { id: "sch-10", kind: "Исполнительная схема", number: "ИС-ВК-07", title: "Проходки через противопожарные перегородки техподполья", date: "11.10.2026", sheets: 1, issuer: "ООО «МонтажИнжиниринг»", file: "ИС-ВК-07.pdf", fileState: "Проверен", actIds: ["act-1"] }
  ],

  materials: [
    {
      id: "mat-1",
      scope: "object",
      displayName: "Труба стальная оцинкованная ВГП Ду 50×3,5",
      canonicalName: "Труба стальная оцинкованная ВГП ГОСТ 3262-75 Ду 50×3,5",
      brand: "ВГП Ду 50×3,5 оц.",
      manufacturer: "АО «Уральский трубный завод»",
      category: "Трубопроводы",
      unit: "м",
      origin: "Общая библиотека",
      snapshotOutdated: true,
      snapshotNote: "В общей библиотеке добавлен обновлённый сертификат соответствия от 01.10.2026",
      ready: true,
      attention: false,
      note: "Основная магистраль ХВС/ГВС подвала",
      documents: [
        {
          id: "mdoc-1",
          kind: "Сертификат соответствия",
          number: "РОСС RU.АВ01.Н04218",
          docDate: "15.03.2025",
          dateMeaning: "Дата выдачи",
          validFrom: "15.03.2025",
          validUntil: "14.03.2028",
          sheets: 2,
          issuer: "ОС «ПромСтандарт»",
          file: "Труба_ВГП_Ду50_Сертификат_Н04218.pdf",
          fileState: "Проверен",
          size: "428 КБ",
          source: "Снимок общей карточки",
          usedOnObject: true,
          attention: false,
          attentionNote: "",
          validityState: "Действует",
          ocrStatus: "Подтверждено (AI Vision)",
          completeness: "Комплектный (2 л.)"
        },
        {
          id: "mdoc-2",
          kind: "Паспорт качества",
          number: "ПК-2026/0841",
          docDate: "22.09.2026",
          dateMeaning: "Дата приёмки партии",
          validFrom: "",
          validUntil: "",
          sheets: 1,
          issuer: "АО «Уральский трубный завод»",
          file: "ПК-2026-0841_партия_14.pdf",
          fileState: "Проверен",
          size: "312 КБ",
          source: "Объект / партия",
          usedOnObject: true,
          attention: false,
          attentionNote: "",
          validityState: "Бессрочный",
          ocrStatus: "Распознано локально (OCR)",
          completeness: "Комплектный (1 л.)"
        }
      ],
      recognitionHistory: [
        { id: "rh-1", date: "04.12.2026 11:18", docNumber: "ПК-2026/0841", engine: "Локальный OCR (Tesseract)", status: "Применено", confidence: "96%", fields: "Тип, Номер, Дата приёмки, Листов: 1", cost: "0 $" },
        { id: "rh-2", date: "02.12.2026 16:40", docNumber: "РОСС RU.АВ01.Н04218", engine: "OpenRouter · Gemini 2.5 Flash", status: "Применено", confidence: "99%", fields: "Тип, Номер, Действует с/до, Орган", cost: "0.0011 $" }
      ]
    },
    {
      id: "mat-2",
      scope: "object",
      displayName: "Кран шаровой фланцевый Ду 50 Ру 16",
      canonicalName: "Кран шаровой стальной фланцевый КШ.Ц.Ф Ду 50 Ру 16",
      brand: "КШ.Ц.Ф-50-16",
      manufacturer: "ООО «Арматура-Про»",
      category: "Запорная арматура",
      unit: "шт",
      origin: "Общая библиотека",
      snapshotOutdated: false,
      snapshotNote: "",
      ready: true,
      attention: true,
      note: "Сверить дату в паспорте партии № 7",
      documents: [
        {
          id: "mdoc-3",
          kind: "Декларация о соответствии",
          number: "ЕАЭС N RU Д-RU.РА02.В.11904/24",
          docDate: "09.02.2024",
          dateMeaning: "Дата регистрации",
          validFrom: "09.02.2024",
          validUntil: "08.02.2029",
          sheets: 1,
          issuer: "ФСА Росаккредитация",
          file: "Декларация_КШ50_11904.pdf",
          fileState: "Проверен",
          size: "256 КБ",
          source: "Снимок общей карточки",
          usedOnObject: true,
          attention: false,
          attentionNote: "",
          validityState: "Действует",
          ocrStatus: "Подтверждено (AI Vision)",
          completeness: "Комплектный (1 л.)"
        },
        {
          id: "mdoc-4",
          kind: "Паспорт изделия",
          number: "ПС-7710-26",
          docDate: "18.09.2026",
          dateMeaning: "Дата штампа ОТК",
          validFrom: "",
          validUntil: "",
          sheets: 4,
          issuer: "ООО «Арматура-Про»",
          file: "Паспорт_КШ50_7710.pdf",
          fileState: "Проверен",
          size: "1,4 МБ",
          source: "Объект / партия",
          usedOnObject: true,
          attention: true,
          attentionNote: "Год в штампе ОТК на листе 4 требует визуальной сверки",
          validityState: "Бессрочный",
          ocrStatus: "Требует сверки (1 поле)",
          completeness: "4 л. (обработаны л. 1, 4)"
        }
      ],
      recognitionHistory: [
        { id: "rh-3", date: "04.12.2026 14:05", docNumber: "ПС-7710-26", engine: "OpenRouter · Gemini 2.5 Flash", status: "На сверке", confidence: "74%", fields: "Номер подтверждён; Дата штампа ОТК — конфликт OCR", cost: "0.0018 $" }
      ]
    },
    {
      id: "mat-3",
      scope: "object",
      displayName: "Труба полипропиленовая армированная стекловолокном PN20 Ø32",
      canonicalName: "Труба PP-R/GF/PP-R PN20 Ø32×5,4",
      brand: "PP-R Fiber PN20 Ø32",
      manufacturer: "ООО «ПолимерПайп»",
      category: "Трубопроводы",
      unit: "м",
      origin: "Общая библиотека",
      snapshotOutdated: false,
      snapshotNote: "",
      ready: true,
      attention: false,
      note: "Стояки ГВС/ХВС жилых этажей",
      documents: [
        {
          id: "mdoc-5",
          kind: "Сертификат соответствия",
          number: "РОСС RU.НВ11.Н09821",
          docDate: "12.05.2025",
          dateMeaning: "Дата выдачи",
          validFrom: "12.05.2025",
          validUntil: "11.05.2028",
          sheets: 2,
          issuer: "ОС «ПолимерТест»",
          file: "Сертификат_PPR_PN20.pdf",
          fileState: "Проверен",
          size: "510 КБ",
          source: "Снимок общей карточки",
          usedOnObject: true,
          attention: false,
          attentionNote: "",
          validityState: "Действует",
          ocrStatus: "Подтверждено",
          completeness: "Комплектный (2 л.)"
        }
      ],
      recognitionHistory: []
    },
    {
      id: "mat-4",
      scope: "object",
      displayName: "Цилиндры теплоизоляционные из минеральной ваты Ø57×30 мм",
      canonicalName: "Цилиндры теплоизоляционные фольгированные 57×30",
      brand: "Тизол-ЦФ 57/30",
      manufacturer: "АО «ТеплоИзол»",
      category: "Теплоизоляция",
      unit: "м",
      origin: "Только этот объект",
      snapshotOutdated: false,
      snapshotNote: "",
      ready: false,
      attention: true,
      note: "Нужен обновлённый пожарный сертификат",
      documents: [
        {
          id: "mdoc-6",
          kind: "Сертификат пожарной безопасности",
          number: "C-RU.ПБ04.В.00312",
          docDate: "01.08.2023",
          dateMeaning: "Дата выдачи",
          validFrom: "01.08.2023",
          validUntil: "31.07.2026",
          sheets: 1,
          issuer: "ОС «ПожСертификат»",
          file: "ПожСерт_Тизол_00312.pdf",
          fileState: "Проверен",
          size: "388 КБ",
          source: "Объект / партия",
          usedOnObject: true,
          attention: true,
          attentionNote: "Срок действия истёк 31.07.2026 — запросить продление у поставщика",
          validityState: "Срок истёк",
          ocrStatus: "Подтверждено (OCR)",
          completeness: "Комплектный (1 л.)"
        },
        {
          id: "mdoc-7",
          kind: "Паспорт качества",
          number: "ПК-112/26",
          docDate: "05.10.2026",
          dateMeaning: "Дата выдачи",
          validFrom: "",
          validUntil: "",
          sheets: 1,
          issuer: "АО «ТеплоИзол»",
          file: "",
          fileState: "Не прикреплён",
          size: "—",
          source: "Объект / партия",
          usedOnObject: true,
          attention: true,
          attentionNote: "Не прикреплён скан паспорта",
          validityState: "Бессрочный",
          ocrStatus: "Нет файла",
          completeness: "Без файла"
        }
      ],
      recognitionHistory: []
    },
    {
      id: "mat-5",
      scope: "object",
      displayName: "Муфта противопожарная Ду 50",
      canonicalName: "Муфта противопожарная манжетная ПМ-50 EI 180",
      brand: "ПМ-50 EI 180",
      manufacturer: "ООО «ОгнеБарьер»",
      category: "Противопожарные изделия",
      unit: "шт",
      origin: "Общая библиотека",
      snapshotOutdated: false,
      snapshotNote: "",
      ready: true,
      attention: false,
      note: "Проходки через перекрытия и перегородки",
      documents: [
        {
          id: "mdoc-8",
          kind: "Сертификат соответствия ТР ЕАЭС 043",
          number: "ЕАЭС RU C-RU.ПБ68.В.01944/25",
          docDate: "20.01.2025",
          dateMeaning: "Дата выдачи",
          validFrom: "20.01.2025",
          validUntil: "19.01.2030",
          sheets: 2,
          issuer: "ОС «ОгнеТест»",
          file: "Серт_ПМ50_01944.pdf",
          fileState: "Проверен",
          size: "612 КБ",
          source: "Снимок общей карточки",
          usedOnObject: true,
          attention: false,
          attentionNote: "",
          validityState: "Действует",
          ocrStatus: "Подтверждено",
          completeness: "Комплектный (2 л.)"
        }
      ],
      recognitionHistory: []
    },
    {
      id: "mat-lib-6",
      scope: "library",
      displayName: "Клапан балансировочный Ду 40 Ру 16",
      canonicalName: "Клапан ручной балансировочный Ду 40 Ру 16",
      brand: "БалК-40",
      manufacturer: "ООО «Арматура-Про»",
      category: "Регулирующая арматура",
      unit: "шт",
      origin: "Общая библиотека",
      snapshotOutdated: false,
      snapshotNote: "",
      ready: true,
      attention: false,
      note: "Доступно для добавления в любой объект",
      documents: [
        {
          id: "mdoc-9",
          kind: "Декларация о соответствии",
          number: "ЕАЭС N RU Д-RU.РА02.В.20410/25",
          docDate: "10.04.2025",
          dateMeaning: "Дата регистрации",
          validFrom: "10.04.2025",
          validUntil: "09.04.2030",
          sheets: 1,
          issuer: "ФСА Росаккредитация",
          file: "Декл_БалК40.pdf",
          fileState: "Проверен",
          size: "240 КБ",
          source: "Общая библиотека",
          usedOnObject: false,
          attention: false,
          attentionNote: "",
          validityState: "Действует",
          ocrStatus: "Подтверждено",
          completeness: "Комплектный (1 л.)"
        }
      ],
      recognitionHistory: []
    }
  ],

  acts: [
    {
      id: "act-1",
      checked: true,
      finalNumber: "1-ВК",
      suffix: "ВК",
      number: 1,
      actKind: "АОСР",
      workName: "Монтаж магистральных трубопроводов ХВС и ГВС в техническом подполье",
      location: "Техническое подполье, секция 1",
      level2: "Участок магистралей ввода",
      level3: "",
      level: "отм. -3.100",
      axes: "оси 1–4 / А–В",
      volume: "148,5",
      unit: "м",
      startDate: "05.10.2026",
      endDate: "10.10.2026",
      actDate: "11.10.2026",
      status: "Готов",
      revision: 1,
      releaseInfo: "Выпущен 04.12.2026 16:20 · комплект закреплён · данные не менялись",
      nextWorks: "Тепловая изоляция трубопроводов и зашивка инженерных шахт",
      copies: 3,
      additionalInfo: "Сварные соединения проверены визуально-измерительным контролем (100%).",
      manualAppendices: "",
      note: "Включён реестр схем и протоколов (>5)",
      signatories: {
        CustomerSupervisor: "p-1",
        GeneralContractor: "p-2",
        GeneralContractorSupervisor: "p-3",
        Designer: "p-4",
        Contractor: "",
        Other1: ""
      },
      designLinks: [{ rdId: "rd-1", inPoint2: true, inPoint6: true }],
      materialLinks: [
        { matId: "mat-1", nameOverride: "", docIds: ["mdoc-1", "mdoc-2"] },
        { matId: "mat-2", nameOverride: "", docIds: ["mdoc-3", "mdoc-4"] },
        { matId: "mat-5", nameOverride: "", docIds: ["mdoc-8"] }
      ],
      schemeIds: ["sch-1", "sch-2", "sch-4", "sch-9", "sch-10"],
      protocolIds: ["sch-7", "sch-8"],
      normativeIds: ["ntd-1", "ntd-2", "ntd-6"],
      customNormatives: [],
      historyRevisions: [
        { rev: 1, date: "04.12.2026 16:20", status: "Готов", summary: "Официальный выпуск · DOCX + XLSX реестр схем + 9 копий" }
      ]
    },
    {
      id: "act-2",
      checked: true,
      finalNumber: "2-ВК",
      suffix: "ВК",
      number: 2,
      actKind: "АОСР",
      workName: "Монтаж узла ввода водопровода и запорной арматуры",
      location: "Помещение водомерного узла",
      level2: "",
      level3: "",
      level: "отм. -3.100",
      axes: "оси 1–2 / А–Б",
      volume: "1",
      unit: "компл.",
      startDate: "06.10.2026",
      endDate: "09.10.2026",
      actDate: "11.10.2026",
      status: "Подписан",
      revision: 2,
      releaseInfo: "Подписан 12.10.2026 · ред. 2 (исходная ред. 1 в архиве)",
      nextWorks: "Гидравлические испытания и пусконаладка узла учёта",
      copies: 3,
      additionalInfo: "",
      manualAppendices: "Паспорт счётчика воды ВСХд-50 № 99412",
      note: "Подписанный оригинал сдан технадзору",
      signatories: {
        CustomerSupervisor: "p-1",
        GeneralContractor: "p-2",
        GeneralContractorSupervisor: "p-3",
        Designer: "",
        Contractor: "",
        Other1: ""
      },
      designLinks: [{ rdId: "rd-1", inPoint2: true, inPoint6: true }],
      materialLinks: [
        { matId: "mat-1", nameOverride: "", docIds: ["mdoc-1", "mdoc-2"] },
        { matId: "mat-2", nameOverride: "", docIds: ["mdoc-3"] }
      ],
      schemeIds: ["sch-1"],
      protocolIds: ["sch-7"],
      normativeIds: ["ntd-1", "ntd-2"],
      customNormatives: [],
      historyRevisions: [
        { rev: 2, date: "12.10.2026 10:15", status: "Подписан", summary: "Подписанная редакция · SHA-256 подтверждён" },
        { rev: 1, date: "11.10.2026 17:40", status: "Готов", summary: "Первичный выпуск до корректировки" }
      ]
    },
    {
      id: "act-3",
      checked: false,
      finalNumber: "3-ВК",
      suffix: "ВК",
      number: 3,
      actKind: "АОСР",
      workName: "Монтаж стояков ХВС и ГВС из полипропиленовых труб (секция 1)",
      location: "Секция 1, санузловые шахты",
      level2: "Этажи 1–6",
      level3: "",
      level: "отм. +0.000…+18.600",
      axes: "оси 2–4 / Б–В",
      volume: "216",
      unit: "м",
      startDate: "11.10.2026",
      endDate: "14.10.2026",
      actDate: "15.10.2026",
      status: "Готов",
      revision: 1,
      releaseInfo: "Черновик DOCX не формировался",
      nextWorks: "Устройство зашивки коммуникационных шахт ГКЛВ",
      copies: 3,
      additionalInfo: "",
      manualAppendices: "",
      note: "",
      signatories: {
        CustomerSupervisor: "p-1",
        GeneralContractor: "p-2",
        GeneralContractorSupervisor: "p-3",
        Designer: "",
        Contractor: "",
        Other1: ""
      },
      designLinks: [{ rdId: "rd-2", inPoint2: true, inPoint6: true }],
      materialLinks: [{ matId: "mat-3", nameOverride: "", docIds: ["mdoc-5"] }],
      schemeIds: ["sch-3"],
      protocolIds: ["sch-8"],
      normativeIds: ["ntd-1", "ntd-2"],
      customNormatives: [],
      historyRevisions: []
    },
    {
      id: "act-4",
      checked: true,
      finalNumber: "4-ВК",
      suffix: "ВК",
      number: 4,
      actKind: "АОСР",
      workName: "Устройство тепловой изоляции трубопроводов ГВС в техподполье",
      location: "Техническое подполье, секция 1",
      level2: "",
      level3: "",
      level: "отм. -3.100",
      axes: "оси 1–4 / А–В",
      volume: "148,5",
      unit: "м",
      startDate: "16.10.2026",
      endDate: "14.10.2026",
      actDate: "16.10.2026",
      status: "Черновик",
      revision: 1,
      releaseInfo: "Есть замечания готовности (ошибка дат и просроченный сертификат)",
      nextWorks: "Маркировка трубопроводов и сдача помещения техподполья",
      copies: 3,
      additionalInfo: "",
      manualAppendices: "",
      note: "Исправить дату окончания и сертификат Тизол",
      signatories: {
        CustomerSupervisor: "p-1",
        GeneralContractor: "p-2",
        GeneralContractorSupervisor: "",
        Designer: "",
        Contractor: "",
        Other1: ""
      },
      designLinks: [{ rdId: "rd-1", inPoint2: true, inPoint6: false }],
      materialLinks: [{ matId: "mat-4", nameOverride: "", docIds: ["mdoc-6", "mdoc-7"] }],
      schemeIds: ["sch-5"],
      protocolIds: [],
      normativeIds: ["ntd-4"],
      customNormatives: [],
      historyRevisions: []
    },
    {
      id: "act-5",
      checked: false,
      finalNumber: "5-ВК",
      suffix: "ВК",
      number: 5,
      actKind: "АОСР",
      workName: "Устройство противопожарных муфт в проходках перекрытий",
      location: "Секция 1, межэтажные перекрытия",
      level2: "",
      level3: "",
      level: "отм. +3.100…+18.600",
      axes: "оси 2–4 / Б–В",
      volume: "24",
      unit: "шт",
      startDate: "15.10.2026",
      endDate: "",
      actDate: "",
      status: "Черновик",
      revision: 1,
      releaseInfo: "Не заполнены дата окончания и дата акта",
      nextWorks: "",
      copies: 3,
      additionalInfo: "",
      manualAppendices: "",
      note: "Ожидаем схему от прораба",
      signatories: {
        CustomerSupervisor: "p-1",
        GeneralContractor: "p-2",
        GeneralContractorSupervisor: "p-3",
        Designer: "",
        Contractor: "",
        Other1: ""
      },
      designLinks: [{ rdId: "rd-2", inPoint2: true, inPoint6: true }],
      materialLinks: [{ matId: "mat-5", nameOverride: "", docIds: ["mdoc-8"] }],
      schemeIds: [],
      protocolIds: [],
      normativeIds: ["ntd-1"],
      customNormatives: [],
      historyRevisions: []
    },
    {
      id: "act-6",
      checked: false,
      finalNumber: "1-ОВ",
      suffix: "ОВ",
      number: 1,
      actKind: "АОСР",
      workName: "Монтаж магистральных трубопроводов системы отопления в подвале",
      location: "Техническое подполье, секции 1–2",
      level2: "",
      level3: "",
      level: "отм. -3.100",
      axes: "оси 1–6 / А–Г",
      volume: "192",
      unit: "м",
      startDate: "18.10.2026",
      endDate: "20.10.2026",
      actDate: "21.10.2026",
      status: "Черновик",
      revision: 1,
      releaseInfo: "У схемы ИС-ОВ-01 не прикреплён PDF",
      nextWorks: "Гидравлические испытания и антикоррозионная окраска",
      copies: 3,
      additionalInfo: "",
      manualAppendices: "",
      note: "",
      signatories: {
        CustomerSupervisor: "p-1",
        GeneralContractor: "p-2",
        GeneralContractorSupervisor: "p-3",
        Designer: "p-4",
        Contractor: "p-5",
        Other1: ""
      },
      designLinks: [{ rdId: "rd-3", inPoint2: true, inPoint6: true }],
      materialLinks: [{ matId: "mat-1", nameOverride: "Труба стальная ВГП Ду 50 (отопление)", docIds: ["mdoc-1"] }],
      schemeIds: ["sch-6"],
      protocolIds: [],
      normativeIds: ["ntd-1", "ntd-3"],
      customNormatives: [],
      historyRevisions: []
    },
    {
      id: "act-7",
      checked: false,
      finalNumber: "6-ВК",
      suffix: "ВК",
      number: 6,
      actKind: "АОСР",
      workName: "Монтаж стояков ХВС и ГВС секции 2 (дубликат, отменён)",
      location: "Секция 2",
      level2: "",
      level3: "",
      level: "отм. +0.000…+18.600",
      axes: "оси 5–8 / Б–В",
      volume: "0",
      unit: "м",
      startDate: "12.10.2026",
      endDate: "13.10.2026",
      actDate: "14.10.2026",
      status: "Отменён",
      revision: 1,
      releaseInfo: "Отменён · выпуск и правка заблокированы до возврата в «Черновик»",
      nextWorks: "",
      copies: 3,
      additionalInfo: "",
      manualAppendices: "",
      note: "Объединён с актом секции 2 по этажам",
      signatories: {
        CustomerSupervisor: "p-1",
        GeneralContractor: "p-2",
        GeneralContractorSupervisor: "p-3",
        Designer: "",
        Contractor: "",
        Other1: ""
      },
      designLinks: [{ rdId: "rd-2", inPoint2: true, inPoint6: false }],
      materialLinks: [],
      schemeIds: [],
      protocolIds: [],
      normativeIds: ["ntd-1"],
      customNormatives: [],
      historyRevisions: []
    }
  ],

  /* Cross-object synthetic items for Global Search "Все объекты" scope (full switchable objects!) */
  otherObjectsRecords: [
    {
      id: "ext-act-14",
      category: "Акты",
      title: "АОСР № 14-КЖ · Армирование плиты перекрытия 3-го этажа",
      context: "Корпус 1 · Общестроительные работы · отм. +9.300 · Готов",
      objectId: "obj-2",
      objectName: "Корпус 1 · Общестроительные работы",
      section: "acts",
      recordId: "act-obj2-14"
    },
    {
      id: "ext-mat-1",
      category: "Материалы",
      title: "Арматура А500С Ø12 ГОСТ 34028-2016",
      context: "Корпус 1 · Сертификат С-12-88401 (действует до 2028)",
      objectId: "obj-2",
      objectName: "Корпус 1 · Общестроительные работы",
      section: "materials",
      recordId: "mat-obj2-1"
    },
    {
      id: "ext-doc-1",
      category: "Документы",
      title: "Сертификат соответствия № С-12-88401 (Арматура А500С Ø12)",
      context: "Корпус 1 · Общестроительные работы · от 14.02.2025 · Проверен",
      objectId: "obj-2",
      objectName: "Корпус 1 · Общестроительные работы",
      section: "materials",
      recordId: "mat-obj2-1",
      docId: "mdoc-obj2-1"
    },
    {
      id: "ext-rd-1",
      category: "РД",
      title: "26/01-НВК-1 · Наружный водопровод ПЭ100 SDR11 Ø160",
      context: "Наружные сети водоснабжения (Школа 825) · Изм. 1",
      objectId: "obj-3",
      objectName: "Наружные сети водоснабжения",
      section: "design",
      recordId: "rd-obj3-1"
    }
  ],

  /* Additional object datasets so switching objects from Global Search or ObjectPicker is genuinely interactive */
  extraObjectsData: {
    "obj-2": {
      acts: [
        {
          id: "act-obj2-14", checked: false, finalNumber: "14-КЖ", suffix: "КЖ", number: 14, actKind: "АОСР",
          workName: "Армирование монолитной плиты перекрытия 3-го этажа",
          location: "Корпус 1, секция 1", level2: "Плита Пм-3", level3: "", level: "отм. +9.300", axes: "оси 1–6 / А–Г",
          volume: "68,4", unit: "т", startDate: "02.10.2026", endDate: "07.10.2026", actDate: "08.10.2026",
          status: "Готов", revision: 1, releaseInfo: "Выпущен 08.10.2026 · комплект закреплён",
          nextWorks: "Бетонирование плиты перекрытия 3-го этажа", copies: 3, additionalInfo: "", manualAppendices: "", note: "",
          signatories: { CustomerSupervisor: "p-1", GeneralContractor: "p-2", GeneralContractorSupervisor: "p-3", Designer: "p-4", Contractor: "", Other1: "" },
          designLinks: [{ rdId: "rd-obj2-1", inPoint2: true, inPoint6: true }],
          materialLinks: [{ matId: "mat-obj2-1", nameOverride: "", docIds: ["mdoc-obj2-1"] }],
          schemeIds: [], protocolIds: [], normativeIds: ["ntd-5"], customNormatives: ["СП 63.13330.2018 Бетонные и железобетонные конструкции"], historyRevisions: []
        },
        {
          id: "act-obj2-15", checked: false, finalNumber: "15-КЖ", suffix: "КЖ", number: 15, actKind: "АОСР",
          workName: "Бетонирование монолитной плиты перекрытия 3-го этажа",
          location: "Корпус 1, секция 1", level2: "", level3: "", level: "отм. +9.300", axes: "оси 1–6 / А–Г",
          volume: "240", unit: "м3", startDate: "08.10.2026", endDate: "", actDate: "",
          status: "Черновик", revision: 1, releaseInfo: "Ожидает протокол прочности бетона 28 сут.",
          nextWorks: "", copies: 3, additionalInfo: "", manualAppendices: "", note: "",
          signatories: { CustomerSupervisor: "p-1", GeneralContractor: "p-2", GeneralContractorSupervisor: "p-3", Designer: "", Contractor: "", Other1: "" },
          designLinks: [{ rdId: "rd-obj2-1", inPoint2: true, inPoint6: true }],
          materialLinks: [], schemeIds: [], protocolIds: [], normativeIds: ["ntd-5"], customNormatives: [], historyRevisions: []
        }
      ],
      materials: [
        {
          id: "mat-obj2-1", scope: "object", displayName: "Арматура А500С Ø12 ГОСТ 34028-2016",
          canonicalName: "Прокат арматурный периодического профиля А500С Ø12", brand: "А500С Ø12",
          manufacturer: "ПАО «СеверСтальПром»", category: "Металлопрокат", unit: "т",
          origin: "Общая библиотека", snapshotOutdated: false, snapshotNote: "", ready: true, attention: false, note: "Партия № 44",
          documents: [
            { id: "mdoc-obj2-1", kind: "Сертификат соответствия", number: "С-12-88401", docDate: "14.02.2025", dateMeaning: "Дата выдачи", validFrom: "14.02.2025", validUntil: "13.02.2028", sheets: 2, issuer: "ОС «МеталлСертификат»", file: "Сертификат_А500С_88401.pdf", fileState: "Проверен", size: "520 КБ", source: "Снимок общей карточки", usedOnObject: true, attention: false, attentionNote: "", validityState: "Действует", ocrStatus: "Подтверждено", completeness: "Комплектный (2 л.)" }
          ],
          recognitionHistory: []
        }
      ],
      designDocs: [
        { id: "rd-obj2-1", code: "26/02-К1-КЖ3", section: "Конструкции железобетонные. Перекрытия типового этажа", sheets: "л. 1–28", revision: "Изм. 1", date: "12.07.2026", state: "действует", org: "ООО «ПроектБюро-М»", file: "26-02-К1-КЖ3.pdf", fileState: "Проверен", actsCount: 2 }
      ],
      schemes: []
    },
    "obj-3": {
      acts: [
        {
          id: "act-obj3-1", checked: false, finalNumber: "1-НВК", suffix: "НВК", number: 1, actKind: "АОСР",
          workName: "Устройство песчаного основания под наружный водопровод ПЭ100 Ø160",
          location: "Восточный мкр., участок 1–3", level2: "", level3: "", level: "отм. -2.200", axes: "ВК1–ВК4",
          volume: "84", unit: "м", startDate: "12.10.2026", endDate: "14.10.2026", actDate: "15.10.2026",
          status: "Готов", revision: 1, releaseInfo: "Готов к выпуску",
          nextWorks: "Укладка трубопровода ПЭ100 SDR11 Ø160", copies: 4, additionalInfo: "", manualAppendices: "", note: "",
          signatories: { CustomerSupervisor: "p-1", GeneralContractor: "p-2", GeneralContractorSupervisor: "p-3", Designer: "", Contractor: "", Other1: "" },
          designLinks: [{ rdId: "rd-obj3-1", inPoint2: true, inPoint6: true }],
          materialLinks: [], schemeIds: [], protocolIds: [], normativeIds: ["ntd-5"], customNormatives: [], historyRevisions: []
        }
      ],
      materials: [],
      designDocs: [
        { id: "rd-obj3-1", code: "26/01-НВК-1", section: "Наружный водопровод ПЭ100 SDR11 Ø160", sheets: "л. 1–14", revision: "Изм. 1", date: "05.08.2026", state: "действует", org: "ООО «ПроектБюро-М»", file: "26-01-НВК-1_Изм1.pdf", fileState: "Проверен", actsCount: 1 }
      ],
      schemes: []
    }
  },

  /* App commands searchable directly via Global Search (Ctrl+Shift+F) */
  commands: [
    { id: "cmd-batch", title: "Пакетный выпуск АОСР…", context: "Открыть мастер пакетного выпуска (DOCX, XLSX, PDF)", kbd: "", action: "open-batch" },
    { id: "cmd-ai", title: "AI-распознавание и очередь OCR…", context: "Единое окно локального OCR, Ollama и облачного AI", kbd: "", action: "open-ai" },
    { id: "cmd-all-docs", title: "Материалы → Все документы объекта", context: "Открыть общий реестр сертификатов и паспортов всех материалов", kbd: "", action: "open-all-material-docs" },
    { id: "cmd-add-act", title: "Добавить новый акт АОСР", context: "Создать черновик акта в текущем объекте", kbd: "Ctrl+Enter", action: "add-act" },
    { id: "cmd-find", title: "Найти и заменить в таблице", context: "Открыть немодальную панель поиска и замены", kbd: "Ctrl+H", action: "toggle-find-bar" },
    { id: "cmd-appearance", title: "Настройки внешнего вида (тема, плотность, шрифт, ширина)", context: "Независимые параметры интерфейса Compact", kbd: "", action: "open-settings-appearance" },
    { id: "cmd-ai-finance", title: "Настройки AI → Финансы, бюджет и тарифы", context: "Дополнительные параметры лимитов облачного AI", kbd: "", action: "open-settings-finance" },
    { id: "cmd-theme", title: "Переключить светлую / тёмную тему", context: "Мгновенная смена цветовой схемы", kbd: "", action: "toggle-theme" },
    { id: "cmd-inspector", title: "Показать / скрыть правый инспектор", context: "Переключить панель инспектора", kbd: "Alt+Enter", action: "toggle-inspector" },
    { id: "cmd-save", title: "Сохранить изменения объекта", context: "Записать изменения в рабочую базу", kbd: "Ctrl+S", action: "save-object" },
    { id: "cmd-bg", title: "Открыть панель фоновых задач", context: "Очередь OCR, проверка файлов, журнал выпусков", kbd: "", action: "toggle-bg-tray" }
  ],

  recognitionQueue: [
    {
      id: "rq-1",
      file: "Паспорт_КШ50_7710.pdf",
      materialId: "mat-2",
      materialName: "Кран шаровой фланцевый Ду 50 Ру 16",
      engine: "OpenRouter · Gemini 2.5 Flash",
      pages: 4,
      selectedPages: [1, 4],
      status: "На сверке",
      confidence: 74,
      cost: "0.0018 $",
      reviewFields: [
        { key: "Тип документа", value: "Паспорт изделия", status: "Подтверждено", source: "Лист 1 · AI Vision + OCR", confidence: "98%", bbox: { x: 14, y: 12, w: 68, h: 9 } },
        { key: "Номер документа", value: "ПС-7710-26", status: "Подтверждено", source: "Лист 1 · AI Vision + OCR", confidence: "96%", bbox: { x: 18, y: 24, w: 42, h: 7 } },
        { key: "Дата документа (штамп ОТК)", value: "18.09.2026", status: "Требует сверки", source: "Лист 4 · AI Vision (OCR нечитаем)", confidence: "61%", bbox: { x: 40, y: 49, w: 54, h: 17 } },
        { key: "Изготовитель", value: "ООО «Арматура-Про»", status: "Подтверждено", source: "Лист 1 · OCR", confidence: "95%", bbox: { x: 14, y: 36, w: 60, h: 8 } },
        { key: "Количество листов", value: "4", status: "Подтверждено", source: "Метаданные PDF", confidence: "100%", bbox: { x: 14, y: 84, w: 30, h: 6 } }
      ]
    },
    {
      id: "rq-2",
      file: "ПК-2026-0841_партия_14.pdf",
      materialId: "mat-1",
      materialName: "Труба стальная оцинкованная ВГП Ду 50×3,5",
      engine: "Локальный OCR (Tesseract)",
      pages: 1,
      selectedPages: [1],
      status: "Готово (импортировано)",
      confidence: 96,
      cost: "0 $",
      reviewFields: [
        { key: "Тип документа", value: "Паспорт качества", status: "Подтверждено", source: "Лист 1 · OCR", confidence: "97%", bbox: { x: 14, y: 12, w: 60, h: 9 } },
        { key: "Номер документа", value: "ПК-2026/0841", status: "Подтверждено", source: "Лист 1 · OCR", confidence: "96%", bbox: { x: 18, y: 24, w: 46, h: 7 } },
        { key: "Дата приёмки партии", value: "22.09.2026", status: "Подтверждено", source: "Лист 1 · OCR", confidence: "95%", bbox: { x: 18, y: 36, w: 36, h: 7 } }
      ]
    },
    {
      id: "rq-3",
      file: "ПожСерт_Тизол_обновл_2026.pdf",
      materialId: "mat-4",
      materialName: "Цилиндры теплоизоляционные из минеральной ваты Ø57×30 мм",
      engine: "Локальный OCR + Ollama (qwen2.5vl)",
      pages: 2,
      selectedPages: [1],
      status: "В очереди",
      confidence: 0,
      cost: "0 $",
      reviewFields: [
        { key: "Тип документа", value: "Сертификат пожарной безопасности", status: "Черновик", source: "Ожидает запуска", confidence: "—", bbox: { x: 14, y: 12, w: 72, h: 9 } }
      ]
    }
  ],

  backgroundTasks: [
    { id: "bg-1", type: "OCR / AI", title: "Паспорт_КШ50_7710.pdf — 1 поле требует визуальной сверки", status: "Требует внимания", time: "14:05", action: "open-ai" },
    { id: "bg-2", type: "Проверка файлов", title: "Проверено 12 файлов объекта · повреждённых 0 · без файла 2", status: "Готово", time: "14:02", action: "open-files" },
    { id: "bg-3", type: "Пакетный выпуск", title: "Комплект 04.12.2026 (2 акта: DOCX + XLSX + PDF) · SHA-256 ОК", status: "Завершено", time: "Вчера", action: "open-batch-history" }
  ],

  batchHistory: [
    { id: "bh-1", date: "04.12.2026 16:20", actsCount: 2, ready: 2, drafts: 0, skipped: 0, formats: "DOCX · XLSX · Приложения · Общий PDF (18 стр.)", folder: "C:\\DocSetExports\\Корпус2_ВК_2026-12-04", shaOk: true },
    { id: "bh-2", date: "01.12.2026 11:05", actsCount: 4, ready: 2, drafts: 1, skipped: 1, formats: "DOCX · XLSX · Приложения", folder: "C:\\DocSetExports\\Корпус2_ВК_2026-12-01", shaOk: true }
  ],

  aiSettings: {
    mode: "controlled", // local | controlled | strict
    consentGranted: true,
    activeProfile: "prof-1",
    localOllamaModel: "qwen2.5vl:7b",
    retentionDays: 30,
    monthlyUserLimitUsd: "10.00",
    monthlyProfileLimitUsd: "5.00",
    perOpLimitUsd: "0.05",
    perBatchLimitUsd: "0.50",
    spentMonthUsd: "0.14",
    profiles: [
      { id: "prof-1", name: "OpenRouter · Gemini 2.5 Flash", provider: "OpenRouter", model: "google/gemini-2.5-flash", role: "Основной", enabled: true, hasKey: true },
      { id: "prof-2", name: "Локальный Ollama (без облака)", provider: "Ollama Local", model: "qwen2.5vl:7b", role: "Резервный", enabled: true, hasKey: false }
    ]
  }
};
