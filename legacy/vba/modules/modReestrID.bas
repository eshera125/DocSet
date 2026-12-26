Attribute VB_Name = "modReestrID"
Option Explicit

Public Sub createReestrByActs()
    ОбновитьРеестрПоАктам
    Dim idID, ИмяКомплекта, ШифрКомплекта   As String
    Dim имяФайлаШаблона As String
    Dim путьШаблона, новаяПапка As String
    Dim objExcel, wb, ws, wsmain As Object

    имяФайлаШаблона = "[шаблоны]\" & "Реестр ИД.xlsx"
    путьШаблона = Replace(ThisWorkbook.fullName, ThisWorkbook.Name, имяФайлаШаблона)
    новаяПапка = NewFolderReestrName & Application.PathSeparator
    idID = Range("тНомерИД").value
    ШифрКомплекта = Range("тИД[id]").Find(idID, , xlValues, 1).Offset(, Range("тИД[Номер комплекта]").column - 1).value
    ИмяКомплекта = Range("тИД[id]").Find(idID, , xlValues, 1).Offset(, Range("тИД[Название комплекта ИД]").column - 1).value
    Set wsmain = ActiveWorkbook.Sheets("qРеестрПоАктам")
    '    wsmain.ListObjects("qПриложенияСхемыПротоколы").Range.AutoFilter Field:=1, _
         '            Criteria1:=CStr(idAct), Operator:=xlAnd
    wsmain.Range("qРеестрПоАктам").Copy

    Set objExcel = New Excel.Application
    objExcel.visible = False
    Set wb = objExcel.Workbooks.Open(путьШаблона)
    wb.Application.DisplayAlerts = False
    Set ws = wb.Sheets(1)
    ws.Range("Таблица1").Select
    ws.Paste
    
    ws.Range("название_объекта").value = Range("название_объекта").value & " " & Range("адрес_объекта").value
    ws.Range("заказчик").value = ws.Range("заказчик").value & Range("наименование_заказчика").value
    ws.Range("генподрядчик").value = ws.Range("генподрядчик").value & Range("наименование_генподрядчика").value
    ws.Range("подрядчик").value = ws.Range("подрядчик").value & Range("наименование_подрядчика").value
    ws.Range("номер_ид").value = ws.Range("номер_ид").value & " " & ШифрКомплекта
    ws.Range("название_реестра").value = ИмяКомплекта

    wb.SaveAs fileName:=новаяПапка & Replace_symbols(ШифрКомплекта & "_" & Left(ИмяКомплекта, 30)) & ".xlsx"   ' Записать в новый файл
    wb.Close True
    objExcel.Quit
    Shell "explorer.exe" & " " & новаяПапка, vbNormalFocus
End Sub
Public Sub createReestrByTypes()
    ОбновитьРеестрПоТипам
    Dim idID, ИмяКомплекта, ШифрКомплекта   As String
    Dim имяФайлаШаблона As String
    Dim путьШаблона, новаяПапка As String
    Dim objExcel, wb, ws, wsmain As Object
    
    idID = Range("тНомерИД").value
    ШифрКомплекта = Range("тИД[id]").Find(idID, , xlValues, 1).Offset(, Range("тИД[Номер комплекта]").column - 1).value
    ИмяКомплекта = Range("тИД[id]").Find(idID, , xlValues, 1).Offset(, Range("тИД[Название комплекта ИД]").column - 1).value
    
    имяФайлаШаблона = "[шаблоны]\" & "Реестр ИД.xlsx"
    путьШаблона = Replace(ThisWorkbook.fullName, ThisWorkbook.Name, имяФайлаШаблона)
    новаяПапка = NewFolderReestrName & Application.PathSeparator
    Set wsmain = ActiveWorkbook.Sheets("qРеестрПоТипам")
    wsmain.Range("qРеестрПоТипам").Copy
    Set objExcel = New Excel.Application
    objExcel.visible = False
    Set wb = objExcel.Workbooks.Open(путьШаблона)
    wb.Application.DisplayAlerts = False
    Set ws = wb.Sheets(1)
    ws.Range("Таблица1").Select
    ws.Paste
    
    ws.Range("название_объекта").value = Range("название_объекта").value & " " & Range("адрес_объекта").value
    ws.Range("заказчик").value = ws.Range("заказчик").value & Range("наименование_заказчика").value
    ws.Range("генподрядчик").value = ws.Range("генподрядчик").value & Range("наименование_генподрядчика").value
    ws.Range("подрядчик").value = ws.Range("подрядчик").value & Range("наименование_подрядчика").value
    ws.Range("номер_ид").value = Range("тИД[id]").Find(idID, , xlValues, 1).Offset(, Range("тИД[Номер комплекта]").column - 1).value
    ws.Range("название_реестра").value = ИмяКомплекта
    
    wb.SaveAs fileName:=новаяПапка & Replace_symbols(ШифрКомплекта & "_" & Left(ИмяКомплекта, 30)) & ".xlsx"   ' Записать в новый файл
    wb.Close True
    objExcel.Quit
    Shell "explorer.exe" & " " & новаяПапка, vbNormalFocus
End Sub

