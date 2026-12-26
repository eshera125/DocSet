Attribute VB_Name = "modHelpers"
Option Explicit
Option Private Module
Public Function Replace_symbols(ByVal txt As String) As String
    Dim st          As String
    Dim i           As Integer
    st = "«»:;~?!@/\#$%^&*=|`""" & Chr(10) & ChrW(216) & ChrW(&H2205) & Chr(9)
    For i = 1 To Len(st$)
        txt = Replace(txt, Mid(st$, i, 1), "_")
    Next
    Replace_symbols = txt
End Function
Public Function newFolderName() As String
    newFolderName = Replace(ThisWorkbook.fullName, ThisWorkbook.Name, "Акты")
    If Dir(newFolderName, vbDirectory) = "" Then MkDir newFolderName
    newFolderName = newFolderName & "\Акты на " & Get_Now
    MkDir newFolderName
End Function
Public Function NewFolderReestrName() As String
    NewFolderReestrName = Replace(ThisWorkbook.fullName, ThisWorkbook.Name, "ИД")
    If Dir(NewFolderReestrName, vbDirectory) = "" Then MkDir NewFolderReestrName
    NewFolderReestrName = NewFolderReestrName & "\ИД на " & Get_Now
    MkDir NewFolderReestrName
End Function
Public Function NewFolderAVKName() As String
    NewFolderAVKName = Replace(ThisWorkbook.fullName, ThisWorkbook.Name, "АВК")
    If Dir(NewFolderAVKName, vbDirectory) = "" Then MkDir NewFolderAVKName
    'NewFolderAVKName = NewFolderAVKName & "\АВК на " & Get_Now
    'MkDir NewFolderAVKName
End Function
Public Function Get_Now() As String: Get_Now = Get_Date & " в " & Get_Time: End Function
Public Function Get_Date() As String: Get_Date = Day(Now) & "-" & Month(Now) & "-" & Year(Now): End Function
Public Function Get_Time() As String: Get_Time = Hour(Now) & "-" & Minute(Now) & "-" & Second(Now): End Function
Public Function GetMonth(m As Integer)
    GetMonth = Choose(m, "января", "февраля", "марта", "апреля", "мая", "июня", "июля", "августа", "сентября", "октября", "ноября", "декабря")
End Function
' Функция проверяет дату и возвращает соответствующий месяц или пустую строку
Function GetMonthString(дата As Variant) As String
    If IsEmpty(дата) Or дата = 0 Then
        GetMonthString = ""
    Else
        GetMonthString = GetMonth(Month(дата))
    End If
End Function

Public Function getPeople(id)
    Dim row         As Range
    Dim Реквизиты, НомерНРС As String

    For Each row In Range("т_Люди").Rows
        If CStr(id) = row.Cells(Range("т_Люди[id]").column) Then

            If row.Cells(Range("т_Люди[Идентификационный номер специалиста в НРС и дата]").column) <> "" Then
                НомерНРС = ", " & _
                        row.Cells(Range("т_Люди[Идентификационный номер специалиста в НРС и дата]").column)
            End If

            If row.Cells(Range("т_Люди[Включать реквизиты организации]").column) = "да" Then
                Реквизиты = ". " & row.Cells(Range("т_Люди[Реквизиты организации]").column)
            End If

            getPeople = row.Cells(Range("т_Люди[Должность]").column) & " " & _
                    row.Cells(Range("т_Люди[Организация]").column) & " " & _
                    row.Cells(Range("т_Люди[ФИО]").column) & " " & _
                    row.Cells(Range("т_Люди[Реквизиты распорядительного документа]").column) & _
                    НомерНРС & Реквизиты

        End If
    Next row
End Function

Public Function getFIO(id)
    Dim arr         As Variant
    'функция извлекает ФИО из таблицы Люди по id
    Dim row         As Range
    For Each row In Range("т_Люди").Rows
        If CStr(id) = row.Cells(1) Then

            If Range("ФИО_подписантов") = "да" Then
                arr = Split(row.Cells(Range("т_Люди[ФИО]").column))
                If UBound(arr) > 1 Then
                    getFIO = arr(0) & " " & Left(arr(1), 1) & "." & Left(arr(2), 1) & "."
                Else
                    getFIO = row.Cells(Range("т_Люди[ФИО]").column)
                End If
            Else
                getFIO = row.Cells(Range("т_Люди[ФИО]").column)
            End If


        End If
    Next row
End Function

Public Function getCompany(id)
    'функция извлекает наименование организации из таблицы Люди по id
    Dim row         As Range
    For Each row In Range("т_Люди").Rows
        If CStr(id) = row.Cells(1) Then
            getCompany = row.Cells(5)
        End If
    Next row
End Function
Public Function getRole(id)
    'функция извлекает должность из таблицы Люди по id
    Dim row         As Range
    For Each row In Range("т_Люди").Rows
        If CStr(id) = row.Cells(1) Then
            getRole = row.Cells(4)
        End If
    Next row
End Function

Public Function ExtractId(ByVal txt As String) As Integer
    'функция извлекает id между квадратными скобками
    If InStr(txt, "]") > 0 Then
        ExtractId = Replace(Split(txt, "]")(0), "[", "")
    End If
End Function
Public Function ExtractAllIds(ByVal txt As String) As Variant
    Dim parts()     As String
    Dim Ids()       As Integer
    Dim i           As Integer
    Dim idCount     As Integer

    ' Разделить строку по точке с запятой
    parts = Split(txt, ";")
    
    On Error Resume Next

    ' Выделить память для массива Ids
    ReDim Ids(LBound(parts) To UBound(parts))

    ' Пройтись по всем частям строки
    For i = LBound(parts) To UBound(parts)
        ' Удалить лишние пробелы
        parts(i) = Trim(parts(i))
        ' Извлечь id и добавить его в массив Ids
        Ids(idCount) = ExtractId(parts(i))
        idCount = idCount + 1
    Next i

    ' Урезать массив Ids до фактического количества извлеченных идентификаторов
    ReDim Preserve Ids(0 To idCount - 1)

    ' Вернуть массив Ids
    ExtractAllIds = Ids
End Function
Sub TestExtractAllIds()
    Dim testString  As String
    Dim result      As Variant
    Dim i           As Integer

    testString = "[1] Плита перекрытия ; [2] Свайный фундамент "
    result = ExtractAllIds(testString)

    For i = LBound(result) To UBound(result)
        Debug.Print result(i)
    Next i
End Sub
Function GetActNumber(ByVal rowid As String)
    'Функция составляет номер акта на основании маски, заданной в настройках
    Dim м2, м4, м6, м8, м10, м12 As String
    rowid = rowid - Range("т_База_актов").row + 1
    If Range("мс2") = "" Then м2 = "" Else м2 = Range("т_База_актов[" & Range("мс2") & "]").Cells(rowid)
    If Range("мс4") = "" Then м4 = "" Else м4 = Range("т_База_актов[" & Range("мс4") & "]").Cells(rowid)
    If Range("мс6") = "" Then м6 = "" Else м6 = Range("т_База_актов[" & Range("мс6") & "]").Cells(rowid)
    If Range("мс8") = "" Then м8 = "" Else м8 = Range("т_База_актов[" & Range("мс8") & "]").Cells(rowid)
    If Range("мс10") = "" Then м10 = "" Else м10 = Range("т_База_актов[" & Range("мс10") & "]").Cells(rowid)
    If Range("мс12") = "" Then м12 = "" Else м12 = Range("т_База_актов[" & Range("мс12") & "]").Cells(rowid)
    GetActNumber = Combine_Values("", True, Range("мс1").value, м2, _
            Range("мс3").value, м4, Range("мс5").value, м6, Range("мс7").value, м8, _
            Range("мс9").value, м10, Range("мс11").value, м12)
    'GetActNumber = Range("мс1").Value & м2 & Range("мс3").Value & м4 & Range("мс5").Value & м6 & Range("мс7").Value & м8 & Range("мс9").Value & м10 & Range("мс11").Value & м12
End Function
Sub createReestrMaterials(ByVal rowid, Папка, имяАкта, nReestr As String)
    Dim idAct       As String
    Dim имяФайлаШаблона As String
    Dim путьШаблона As String
    Dim objExcel, wb, ws, wsmain As Object
    Dim id_СК_заказчик As String
    Dim id_Генподрядчик As String
    Dim id_СК_Генподрядчика As String
    Dim id_Подрядчик As String
    Dim id_Авторский_надзор As String
    Dim id_Иное1    As String
    Dim id_Иное2    As String
    Dim id_Иное3    As String

    имяФайлаШаблона = "[шаблоны]\" & "Приложения_материалы.xlsx"
    путьШаблона = Replace(ThisWorkbook.fullName, ThisWorkbook.Name, имяФайлаШаблона)
    idAct = Cells(rowid, Range("т_База_актов[id]").column).value
    Set wsmain = ActiveWorkbook.Sheets("qПриложенияМатериалы")
    wsmain.ListObjects("qПриложенияМатериалы").Range.AutoFilter Field:=1, _
            Criteria1:=CStr(idAct), Operator:=xlAnd
    wsmain.Range("qПриложенияМатериалы[[Индекс]:[Число листов]]").Copy

    Set objExcel = New Excel.Application
    objExcel.visible = False
    Set wb = objExcel.Workbooks.Open(путьШаблона)
    wb.Application.DisplayAlerts = False
    Set ws = wb.Sheets(1)
    ws.Range("Таблица1[№ п/п]").Select
    ws.Paste

    id_СК_заказчик = ExtractId(Cells(rowid, Range("т_База_актов[СК Заказчика]").column).value)
    id_Генподрядчик = ExtractId(Cells(rowid, Range("т_База_актов[Генподрядчик]").column).value)
    id_СК_Генподрядчика = ExtractId(Cells(rowid, Range("т_База_актов[СК Генподрядчика]").column).value)
    id_Подрядчик = ExtractId(Cells(rowid, Range("т_База_актов[Подрядчик]").column).value)
    id_Авторский_надзор = ExtractId(Cells(rowid, Range("т_База_актов[Авторский надзор]").column).value)
    id_Иное1 = ExtractId(Cells(rowid, Range("т_База_актов[Иное лицо 1]").column).value)
    id_Иное2 = ExtractId(Cells(rowid, Range("т_База_актов[Иное лицо 2]").column).value)
    id_Иное3 = ExtractId(Cells(rowid, Range("т_База_актов[Иное лицо 3]").column).value)

    ws.Range("Название_объекта").value = Range("название_объекта").value & " " & Range("адрес_объекта").value
    ws.Range("Название_реестра").value = "Приложение к " & Cells(rowid, Range("т_База_актов[Тип]").column).value & " " & GetActNumber(rowid) & " от " & Cells(rowid, Range("т_База_актов[Дата акта]").column).value & "г."
    ws.Range("Должность_ТНЗ").value = getRole(id_СК_заказчик) & " " & getCompany(id_СК_заказчик)
    ws.Range("ФИО_ТНЗ").value = getFIO(id_СК_заказчик)
    ws.Range("Должность_Г").value = getRole(id_Генподрядчик) & " " & getCompany(id_Генподрядчик)
    ws.Range("ФИО_Г").value = getFIO(id_Генподрядчик)
    ws.Range("Должность_ТНГ").value = getRole(id_СК_Генподрядчика) & " " & getCompany(id_СК_Генподрядчика)
    ws.Range("ФИО_ТНГ").value = getFIO(id_СК_Генподрядчика)
    ws.Range("Должность_АН").value = getRole(id_Авторский_надзор) & " " & getCompany(id_Авторский_надзор)
    ws.Range("ФИО_АН").value = getFIO(id_Авторский_надзор)
    ws.Range("Должность_Пд").value = getRole(id_Подрядчик) & " " & getCompany(id_Подрядчик)
    ws.Range("ФИО_ПД").value = getFIO(id_Подрядчик)

    wb.SaveAs fileName:=Папка & имяАкта & "_Приложение №" & nReestr & ".xlsx"    ' Записать в новый файл
    wb.Close True
    objExcel.Quit
End Sub
Sub createReestrPril(ByVal rowid, Папка, имяАкта, nReestr As String)
    Dim idAct, типАкта As String
    Dim имяФайлаШаблона As String
    Dim путьШаблона As String
    Dim objExcel, wb, ws, wsmain As Object
    Dim id_СК_заказчик As String
    Dim id_Генподрядчик As String
    Dim id_СК_Генподрядчика As String
    Dim id_Подрядчик As String
    Dim id_Авторский_надзор As String
    Dim id_Иное1    As String
    Dim id_Иное2    As String
    Dim id_Иное3    As String

    имяФайлаШаблона = "[шаблоны]\" & "Приложения_сх_протоколы.xlsx"
    путьШаблона = Replace(ThisWorkbook.fullName, ThisWorkbook.Name, имяФайлаШаблона)
    idAct = Cells(rowid, Range("т_База_актов[id]").column).value
    типАкта = Cells(rowid, Range("т_База_актов[Тип]").column).value
    Set wsmain = ActiveWorkbook.Sheets("qПриложенияСхемыПротоколы")
    wsmain.ListObjects("qПриложенияСхемыПротоколы").Range.AutoFilter Field:=1, _
            Criteria1:=CStr(idAct), Operator:=xlAnd
    wsmain.Range("qПриложенияСхемыПротоколы[[№ п/п]:[Число листов]]").Copy

    Set objExcel = New Excel.Application
    objExcel.visible = False
    Set wb = objExcel.Workbooks.Open(путьШаблона)
    wb.Application.DisplayAlerts = False
    Set ws = wb.Sheets(1)
    ws.Range("Таблица1[№ п/п]").Select
    ws.Paste

    id_СК_заказчик = ExtractId(Cells(rowid, Range("т_База_актов[СК Заказчика]").column).value)
    id_Генподрядчик = ExtractId(Cells(rowid, Range("т_База_актов[Генподрядчик]").column).value)
    id_СК_Генподрядчика = ExtractId(Cells(rowid, Range("т_База_актов[СК Генподрядчика]").column).value)
    id_Подрядчик = ExtractId(Cells(rowid, Range("т_База_актов[Подрядчик]").column).value)
    id_Авторский_надзор = ExtractId(Cells(rowid, Range("т_База_актов[Авторский надзор]").column).value)
    id_Иное1 = ExtractId(Cells(rowid, Range("т_База_актов[Иное лицо 1]").column).value)
    id_Иное2 = ExtractId(Cells(rowid, Range("т_База_актов[Иное лицо 2]").column).value)
    id_Иное3 = ExtractId(Cells(rowid, Range("т_База_актов[Иное лицо 3]").column).value)

    If InStr(типАкта, "АООК") Then
        ws.Range("Заголовок_реестра").value = "Реестр документов, подтверждающих соответствие конструкций предъявляемым к ним требованиям"
    End If
    ws.Range("Название_объекта").value = Range("название_объекта").value & " " & Range("адрес_объекта").value
    ws.Range("Название_реестра").value = "Приложение к " & Cells(rowid, Range("т_База_актов[Тип]").column).value & " " & GetActNumber(rowid) & " от " & Cells(rowid, Range("т_База_актов[Дата акта]").column).value & "г."
    ws.Range("Должность_ТНЗ").value = getRole(id_СК_заказчик) & " " & getCompany(id_СК_заказчик)
    ws.Range("ФИО_ТНЗ").value = getFIO(id_СК_заказчик)
    ws.Range("Должность_Г").value = getRole(id_Генподрядчик) & " " & getCompany(id_Генподрядчик)
    ws.Range("ФИО_Г").value = getFIO(id_Генподрядчик)
    ws.Range("Должность_ТНГ").value = getRole(id_СК_Генподрядчика) & " " & getCompany(id_СК_Генподрядчика)
    ws.Range("ФИО_ТНГ").value = getFIO(id_СК_Генподрядчика)
    ws.Range("Должность_АН").value = getRole(id_Авторский_надзор) & " " & getCompany(id_Авторский_надзор)
    ws.Range("ФИО_АН").value = getFIO(id_Авторский_надзор)
    ws.Range("Должность_Пд").value = getRole(id_Подрядчик) & " " & getCompany(id_Подрядчик)
    ws.Range("ФИО_ПД").value = getFIO(id_Подрядчик)

    wb.SaveAs fileName:=Папка & имяАкта & "_Приложение №" & nReestr & ".xlsx"   ' Записать в новый файл
    wb.Close True
    objExcel.Quit

End Sub

Sub fGraphWorksShow(control As IRibbonControl)
    On Error GoTo ErrorHandler
    
    Dim frm As New fGraphWorks
    frm.show
    
    Exit Sub
    
ErrorHandler:
    MsgBox "Ошибка при открытии формы: " & Err.Description & vbCrLf & _
           "Проверьте наличие таблиц 'т_База_актов' и 'ГрафикИтог'", vbCritical
End Sub

Sub LockColumnsByHeader(sheet As Worksheet, tableName As String, headerNames As Variant)
    Dim tbl As ListObject
    Dim col As ListColumn
    Dim header As Variant
    
    ' Получаем таблицу по имени
    Set tbl = sheet.ListObjects(tableName)
    
    ' Перебираем массив имен заголовков
    For Each header In headerNames
        ' Ищем столбец по имени заголовка
        On Error Resume Next
        Set col = tbl.ListColumns(header)
        On Error GoTo 0
        
        ' Если столбец найден, блокируем его
        If Not col Is Nothing Then
            col.Range.Locked = True
        End If
    Next header
End Sub

