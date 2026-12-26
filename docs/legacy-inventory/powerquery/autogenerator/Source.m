let
    Источник = Excel.CurrentWorkbook(){[Name="тГрафик"]}[Content],
    флтр = Table.SelectRows(Источник, each [Адрес графиков] <> "" and [Адрес графиков] <> null),
    стлб = Table.AddColumn(флтр, "Пользовательский", 
        each if Text.Contains([Адрес графиков],"http") then fGoogleTable([Адрес графиков]) 
        else if Text.Contains([Адрес графиков],":\") then Excel.Workbook(File.Contents([Адрес графиков]), null, true)   
        else #table({"Name", "Data", "Item", "Kind", "Hidden"}, {{"График_API",  fAgenAPI([Адрес графиков]), "График_API", "Table", false}})
    )  
        ,
    разв = Table.ExpandTableColumn(стлб, "Пользовательский", {"Name", "Data", "Item", "Kind", "Hidden"}, {"Name", "Data", "Item", "Kind", "Hidden"}),
    объед = Table.CombineColumns(разв,{"Название", "Item"},Combiner.CombineTextByDelimiter("_", QuoteStyle.None),"Item")
in
    объед