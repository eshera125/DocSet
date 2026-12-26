(colName as text)=>let
    Источник = Table.SelectRows( Table.ExpandListColumn( Table.SelectColumns(т_id,{"id", "ИД", colName}), colName), each Record.FieldValues(_){2} <> null and Record.FieldValues(_){2} <> "")
in
    Источник