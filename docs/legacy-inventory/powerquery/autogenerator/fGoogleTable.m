(пТаблицаГрафика as text) => 
let
    Result = Excel.Workbook(
      Web.Contents("https://docs.google.com/spreadsheets/d/" & Text.Split(пТаблицаГрафика,"/"){5} & "/export?format=xlsx"),
      null,
      true
    )
in
    Result;

[ FunctionQueryBinding = "{""exemplarFormulaName"":""тГрафик""}" ]