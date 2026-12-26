# Inventory: ojr.xlsm

## Sheets

| # | Sheet | State | Part | Tables | Formulas | Data validations |
|---|---|---|---|---|---|---|
| 1 | Настройки | visible | sheet1.xml | тРазделители | 2 | 3 |
| 2 | Обложка | visible | sheet2.xml |  | 0 | 0 |
| 3 | Титульный лист | visible | sheet3.xml |  | 0 | 0 |
| 4 | Раздел 1 | visible | sheet4.xml |  | 0 | 0 |
| 5 | Раздел 2 | visible | sheet5.xml |  | 0 | 0 |
| 6 | Раздел 3 | visible | sheet6.xml | qРаздел3_Итог | 0 | 0 |
| 7 | Раздел 3 разбивка | visible | sheet7.xml |  | 0 | 0 |
| 8 | Раздел 4 | visible | sheet8.xml |  | 0 | 0 |
| 9 | Раздел 5 | visible | sheet9.xml | qРаздел6_Итог | 0 | 0 |
| 10 | Раздел 6 | visible | sheet10.xml |  | 0 | 0 |
| 11 | ярлык | visible | sheet11.xml |  | 0 | 0 |
| 12 | Параметры | hidden | sheet12.xml | qFileNames, tParam | 1 | 0 |

## Structured tables (5)

### тРазделители  (`Настройки`!G13:H23)

- Разделитель
- Комментарий

### qРаздел3_Итог  (`Раздел 3`!A4:E261) — Power Query output (connectionId=11)

- 1
- 2
- 3
- 4
- 5

### qРаздел6_Итог  (`Раздел 5`!A5:C111) — Power Query output (connectionId=13)

- 1
- 2
- 3

### qFileNames  (`Параметры`!E3:E10) — Power Query output (connectionId=8)

- Name

### tParam  (`Параметры`!A3:B4)

- Param
- Value  `= LEFT(CELL("filename",A3),FIND("[",CELL("filename",A3))-1)`

## Defined names

- `ExternalData_1` (hidden) [local sheet 11]: `Параметры!$E$3:$E$10`
- `ExternalData_1` (hidden) [local sheet 5]: `'Раздел 3'!$A$4:$E$261`
- `ExternalData_1` (hidden) [local sheet 8]: `'Раздел 5'!$A$5:$C$111`
- `ВстроеннаяВременнаяШкала_Даты_работ`: `#N/A`
- `_xlnm.Print_Titles` [local sheet 3]: `'Раздел 1'!$3:$4`
- `_xlnm.Print_Titles` [local sheet 4]: `'Раздел 2'!$3:$4`
- `_xlnm.Print_Titles` [local sheet 5]: `'Раздел 3'!$3:$4`
- `_xlnm.Print_Titles` [local sheet 6]: `'Раздел 3 разбивка'!$1:$1`
- `_xlnm.Print_Titles` [local sheet 7]: `'Раздел 4'!$3:$4`
- `_xlnm.Print_Titles` [local sheet 8]: `'Раздел 5'!$4:$5`
- `_xlnm.Print_Titles` [local sheet 9]: `'Раздел 6'!$3:$4`
- `_xlnm.Print_Titles` [local sheet 10]: `ярлык!#REF!`
- `НАСТР_показ_мат`: `Настройки!$E$13`
- `НАСТР_разд3_разд_мат`: `Настройки!$E$15`
- `НАСТР_разд3_разд_работ`: `Настройки!$E$14`
- `НАСТР_разд6_разд_дата_подп`: `Настройки!$E$21`
- `НАСТР_разд6_разд_назв_ном`: `Настройки!$E$19`
- `НАСТР_разд6_разд_ном_раб`: `Настройки!$E$20`
- `НАСТР_разд6_разд_подп_подп`: `Настройки!$E$22`
- `_xlnm.Print_Area` [local sheet 1]: `Обложка!$A$1:$I$55`
- `_xlnm.Print_Area` [local sheet 3]: `'Раздел 1'!$A$1:$F$40`
- `_xlnm.Print_Area` [local sheet 7]: `'Раздел 4'!$A$1:$G$94`
- `_xlnm.Print_Area` [local sheet 9]: `'Раздел 6'!$A$1:$G$28`
- `_xlnm.Print_Area` [local sheet 2]: `'Титульный лист'!$A$1:$AJ$233`
- `_xlnm.Print_Area` [local sheet 10]: `ярлык!$A$1:$F$7`
- `откуда_брать`: `Настройки!$B$6`
- `Срез_Имя_файла`: `#N/A`

## Connections (20)

- id=1 `Запрос — concatAJ` refreshOnLoad=None background=1 cmd=`SELECT * FROM [concatAJ]`
- id=2 `Запрос — fBeforeDelimiter` refreshOnLoad=None background=1 cmd=`SELECT * FROM [fBeforeDelimiter]`
- id=3 `Запрос — fListDates` refreshOnLoad=None background=1 cmd=`SELECT * FROM [fListDates]`
- id=4 `Запрос — fНомераАктов` refreshOnLoad=None background=1 cmd=`SELECT * FROM [fНомераАктов]`
- id=5 `Запрос — fРаздел3` refreshOnLoad=None background=1 cmd=`SELECT * FROM [fРаздел3]`
- id=6 `Запрос — fРаздел6` refreshOnLoad=None background=1 cmd=`SELECT * FROM [fРаздел6]`
- id=7 `Запрос — pWorkBook` refreshOnLoad=None background=1 cmd=`SELECT * FROM [pWorkBook]`
- id=8 `Запрос — qFileNames` refreshOnLoad=1 background=None cmd=`SELECT * FROM [qFileNames]`
- id=9 `Запрос — qДляОбработки` refreshOnLoad=None background=1 cmd=`SELECT * FROM [qДляОбработки]`
- id=10 `Запрос — qНомераАктов` refreshOnLoad=None background=1 cmd=`SELECT * FROM [qНомераАктов]`
- id=11 `Запрос — qРаздел3_Итог` refreshOnLoad=None background=None cmd=`SELECT * FROM [qРаздел3_Итог]`
- id=12 `Запрос — qРаздел3_разбивка` refreshOnLoad=None background=1 cmd=`SELECT * FROM [qРаздел3_разбивка]`
- id=13 `Запрос — qРаздел6_Итог` refreshOnLoad=None background=1 cmd=`SELECT * FROM [qРаздел6_Итог]`
- id=14 `Запрос — Запрос1` refreshOnLoad=None background=1 cmd=`SELECT * FROM [Запрос1]`
- id=15 `Запрос — НАСТР` refreshOnLoad=None background=1 cmd=`SELECT * FROM [НАСТР]`
- id=16 `Запрос — откуда_брать` refreshOnLoad=None background=1 cmd=`SELECT * FROM [откуда_брать]`
- id=17 `Запрос — ПримерФайла` refreshOnLoad=None background=1 cmd=`SELECT * FROM [ПримерФайла]`
- id=18 `Запрос — Раздел 3` refreshOnLoad=None background=1 cmd=`SELECT * FROM [Раздел 3]`
- id=19 `Запрос — Раздел 6` refreshOnLoad=None background=1 cmd=`SELECT * FROM [Раздел 6]`
- id=20 `Запрос — тВсеДанныеВАкт` refreshOnLoad=None background=1 cmd=`SELECT * FROM [тВсеДанныеВАкт]`

## Power Query (DataMashup) — 21 queries

- fParam
- concatAJ
- fListDates
- fBeforeDelimiter
- qFileNames
- откуда_брать
- ПримерФайла
- pWorkBook
- Раздел 3
- fРаздел3
- Раздел 6
- fРаздел6
- qНомераАктов
- fНомераАктов
- qДляОбработки
- qРаздел3_Итог
- qРаздел6_Итог
- тВсеДанныеВАкт
- Запрос1
- НАСТР
- qРаздел3_разбивка

