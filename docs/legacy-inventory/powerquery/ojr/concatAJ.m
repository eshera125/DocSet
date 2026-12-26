let
    Источник = (columnWithTable as any, columnName as text,optional delimiter as text, optional isUnique as logical) => let
    Источник =    
    if isUnique = true 
    then
        Text.Combine(List.Transform( List.Distinct(Table.Column(columnWithTable,columnName)), Text.From), delimiter)
    else
        Text.Combine(List.Transform(Table.Column(columnWithTable,columnName), Text.From), delimiter)
in
    Источник
in
    Источник