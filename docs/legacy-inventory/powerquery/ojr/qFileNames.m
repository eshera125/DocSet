let
    Источник = Folder.Files(fParam("Path")),
    #"Строки с примененным фильтром" = Table.SelectRows(Источник, each [Folder Path] = fParam("Path")),
    #"Строки с примененным фильтром1" = Table.SelectRows(#"Строки с примененным фильтром", each not (Text.Contains([Name], "ОЖР")) and [Extension] = ".xlsm"),
    #"Развернутый элемент Attributes" = Table.ExpandRecordColumn(#"Строки с примененным фильтром1", "Attributes", {"Hidden"}, {"Hidden"}),
    #"Строки с примененным фильтром3" = Table.SelectRows(#"Развернутый элемент Attributes", each [Hidden] = false),
    #"Другие удаленные столбцы" = #table({"Name"},{{"все файлы"}}) & Table.SelectColumns(#"Строки с примененным фильтром3",{"Name"})
in
    #"Другие удаленные столбцы"