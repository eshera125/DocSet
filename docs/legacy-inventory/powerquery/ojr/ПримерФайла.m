let
    Источник = Folder.Files(fParam("Path")),
    #"Строки с примененным фильтром" = Table.SelectRows(Источник, each [Folder Path] = fParam("Path")),
    #"Развернутый элемент Attributes1" = Table.ExpandRecordColumn(#"Строки с примененным фильтром", "Attributes", {"Hidden"}, {"Hidden"}),
    #"Строки с примененным фильтром1" = Table.SelectRows(#"Развернутый элемент Attributes1", each not (Text.Contains([Name], "ОЖР")) and [Extension] = ".xlsm" and [Hidden] = false),
    #"Строки с примененным фильтром2" = if откуда_брать = "все файлы" then #"Строки с примененным фильтром1"
else Table.SelectRows(#"Строки с примененным фильтром1",  each [Name] = откуда_брать),
    #"Автогенератор ИД 5_07 02 23 xlsm" = #"Строки с примененным фильтром2"{0}[Content]
in
    #"Автогенератор ИД 5_07 02 23 xlsm"