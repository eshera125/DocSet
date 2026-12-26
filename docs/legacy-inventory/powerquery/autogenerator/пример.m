let
    #"Строки с примененным фильтром" = Table.SelectRows(Source, each Text.Contains([Item], "График") and [Kind]="Table"),
    #"Строки с примененным фильтром1" = Table.SelectRows(#"Строки с примененным фильтром", each Text.Contains([Адрес графиков], ":\") or Text.Contains([Адрес графиков], "http")){0}[Data]
in
    #"Строки с примененным фильтром1"