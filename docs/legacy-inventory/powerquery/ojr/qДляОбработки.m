let
    Источник = Folder.Files(fParam("Path")),
    #"Развернутый элемент Attributes" = Table.ExpandRecordColumn(Источник, "Attributes", {"Hidden"}, {"Hidden"}),
    #"Строки с примененным фильтром" = Table.SelectRows(#"Развернутый элемент Attributes", each [Folder Path] = fParam("Path") and not (Text.Contains([Name], "ОЖР")) and [Extension] = ".xlsm" and [Hidden] = false),
    #"Строки с примененным фильтром2" = if откуда_брать = "все файлы" then #"Строки с примененным фильтром"
else Table.SelectRows(#"Строки с примененным фильтром",  each [Name] = откуда_брать),
    #"Другие удаленные столбцы" = Table.SelectColumns(#"Строки с примененным фильтром2",{"Content","Name"}),
    #"Переименованные столбцы" = Table.RenameColumns(#"Другие удаленные столбцы",{{"Name", "Имя файла"}})
in
    #"Переименованные столбцы"