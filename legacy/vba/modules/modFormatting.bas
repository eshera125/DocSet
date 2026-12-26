Attribute VB_Name = "modFormatting"
Public Sub ОбновлениеГраниц()
    '    Range("т_База_актов[Наименование работ]").Borders(xlEdgeLeft).LineStyle = xlContinuous
    '    Range("т_База_актов[Наименование работ]").Borders(xlEdgeLeft).Color = -694242
    Range("т_База_актов[ИД]").Borders(xlEdgeLeft).LineStyle = xlContinuous
    Range("т_База_актов[ИД]").Borders(xlEdgeLeft).Color = -694242
    Range("т_База_актов[Дата начала]").Borders(xlEdgeLeft).LineStyle = xlContinuous
    Range("т_База_актов[Дата начала]").Borders(xlEdgeLeft).Color = -694242
    Range("т_База_актов[СК Заказчика]").Borders(xlEdgeLeft).LineStyle = xlContinuous
    Range("т_База_актов[СК Заказчика]").Borders(xlEdgeLeft).Color = -694242
    Range("т_База_актов[Материалы]").Borders(xlEdgeLeft).LineStyle = xlContinuous
    Range("т_База_актов[Материалы]").Borders(xlEdgeLeft).Color = -694242
End Sub
Public Sub ФормулаАвтоназваниеРабот()
End Sub
Sub УсловноеФорматирование()
Attribute УсловноеФорматирование.VB_ProcData.VB_Invoke_Func = " \n14"
    Dim rformat     As Range
    Set rformat = Range("т_База_актов[Создать акт]")
    rformat.FormatConditions.Delete
    rformat.FormatConditions.Add Type:=xlCellValue, Operator:=xlEqual, Formula1:="=""да"""
    With rformat.FormatConditions(1).Interior
        .PatternColorIndex = xlAutomatic
        .Color = 16312802
        .TintAndShade = 0
    End With
    With rformat
        .HorizontalAlignment = xlCenter
        .VerticalAlignment = xlCenter
    End With
    With rformat.Font
        .Color = -694242
        .TintAndShade = 0
    End With
End Sub


Sub scrollToMaterials()
    Application.GoTo Reference:=Cells(ActiveCell.row, Range("т_База_актов[Материалы]").column), Scroll:=True
End Sub
Sub scrollToDates()
    Application.GoTo Reference:=Cells(ActiveCell.row, Range("т_База_актов[Дата начала]").column), Scroll:=True
End Sub
Sub scrollToPeoples()
    Application.GoTo Reference:=Cells(ActiveCell.row, Range("т_База_актов[СК Заказчика]").column), Scroll:=True
End Sub
Sub scrollToRelations()
    Application.GoTo Reference:=Cells(ActiveCell.row, Range("т_База_актов[ИД]").column), Scroll:=True
End Sub
Sub scrollToMain()
    Application.GoTo Reference:=Cells(ActiveCell.row, Range("т_База_актов[Условия производства работ]").column), Scroll:=True
End Sub

Sub добавить_строку_в_базу_актов(control As IRibbonControl)
    Dim ws As Worksheet
    Set ws = Лист3 ' или ThisWorkbook.Sheets("Лист3"), если Лист3 — это кодовое имя
    
    ws.Unprotect

    Dim tbl As ListObject
    Set tbl = ws.ListObjects("т_База_актов")

    Dim targetRow As Long
    targetRow = ActiveCell.row

    If targetRow < tbl.Range.row Then Exit Sub

    Application.ScreenUpdating = False
    Application.Calculation = xlCalculationManual
    Application.EnableEvents = False

    Dim lastRow As Long
    lastRow = tbl.Range.row + tbl.ListRows.Count - 1

    Dim id_act As Long
    On Error Resume Next
    id_act = Application.WorksheetFunction.Max(tbl.ListColumns("id").DataBodyRange) + 1
    On Error GoTo 0
    If id_act < 1 Then id_act = 1

    Dim newRow As ListRow
    If targetRow > lastRow Then
        Set newRow = tbl.ListRows.Add
    Else
        Set newRow = tbl.ListRows.Add(targetRow - tbl.Range.row)
    End If

    newRow.Range.Cells(1, tbl.ListColumns("id").Index).value = id_act

    RenumberIDsAndUpdateAOUK

    Application.EnableEvents = True
    Application.Calculation = xlCalculationAutomatic
    Application.ScreenUpdating = True

    protect_Acts
End Sub
Sub добавить_10_строк_в_базу_актов(control As IRibbonControl)
    Dim ws As Worksheet
    Set ws = Лист3

    ws.Unprotect

    Dim tbl As ListObject
    Set tbl = ws.ListObjects("т_База_актов")

    Dim targetRow As Long
    targetRow = ActiveCell.row

    If targetRow < tbl.Range.row Then Exit Sub

    Application.ScreenUpdating = False
    Application.Calculation = xlCalculationManual
    Application.EnableEvents = False

    Dim lastRow As Long
    lastRow = tbl.Range.row + tbl.ListRows.Count - 1

    Dim id_act As Long
    On Error Resume Next
    id_act = Application.WorksheetFunction.Max(tbl.ListColumns("id").DataBodyRange) + 1
    On Error GoTo 0
    If id_act < 1 Then id_act = 1

    Dim i As Long
    Dim startRow As Long
    startRow = IIf(targetRow > lastRow, tbl.ListRows.Count + 1, targetRow - tbl.Range.row + 1)

    ' Добавляем 10 строк за раз
    For i = 1 To 10
        With tbl.ListRows.Add(startRow + i - 1)
            .Range.Cells(1, tbl.ListColumns("id").Index).value = id_act
            id_act = id_act + 1
        End With
    Next i

    RenumberIDsAndUpdateAOUK

    Application.EnableEvents = True
    Application.Calculation = xlCalculationAutomatic
    Application.ScreenUpdating = True

    protect_Acts
End Sub

Sub УдалитьСтрокиАктов(control As IRibbonControl)
    Лист3.Unprotect
    If ActiveCell.row < Range("т_База_актов").row Then
        Exit Sub
    End If
    On Error GoTo ddd
    If MsgBox("Удалить выделенные строки?", vbYesNo + vbQuestion) = vbYes Then
        Selection.Cells.EntireRow.Delete
    End If
    RenumberIDsAndUpdateAOUK
    protect_Acts
    Exit Sub
ddd:
    MsgBox "Выделите непрерывный диапазон ячеек"
End Sub

Sub добавить_строку_в_базу_схем(control As IRibbonControl)
    Dim rcount As Long, lLastRow As Long, id_act As Long, n As Long
    If ActiveCell.row < Range("т_Схемы").row Then
        Exit Sub
    End If
    Application.ScreenUpdating = False

    rcount = Range("т_Схемы").Rows.Count
    lLastRow = Range("т_Схемы").row + rcount - 1
    id_act = Application.WorksheetFunction.Max(Range("т_Схемы[id]")) + 1

    If ActiveCell.row > lLastRow Then
        Cells(lLastRow, Range("т_Схемы[Тип документа]").column).Select
    End If
    n = Selection.row

    If lLastRow <= n Then
        ActiveSheet.ListObjects("т_Схемы").ListRows.Add AlwaysInsert:=False
        ActiveCell.Offset(1, 0).Select
        Cells(lLastRow + 1, Range("т_Схемы[id]").column).value = id_act
    Else
        Rows(Selection.row + 1).Resize(1).Insert
        ActiveCell.Offset(1, 0).Select
        Cells(Selection.row, Range("т_Схемы[id]").column).value = id_act
    End If

    ' Создание новой папки и гиперссылки
    Dim NewFolderPath As String
    Dim newRow      As Long
    newRow = ActiveCell.row

    If Len(Dir(ThisWorkbook.Path & "\1_Схемы\", vbDirectory)) = 0 Then
        MkDir ThisWorkbook.Path & "\1_Схемы\"
    End If

    ' Задаем путь для новой папки
    NewFolderPath = ThisWorkbook.Path & "\1_Схемы\" & id_act

    ' Создаем новую папку, если она не существует
    If Len(Dir(NewFolderPath, vbDirectory)) = 0 Then
        MkDir NewFolderPath
    End If

    ' Добавляем гиперссылку на новую папку в столбец т_Схемы[id]
    Cells(newRow, Range("т_Схемы[id]").column).Hyperlinks.Add _
            Anchor:=Cells(newRow, Range("т_Схемы[id]").column), _
            Address:=NewFolderPath, _
            TextToDisplay:="Открыть папку"

    Application.ScreenUpdating = True
End Sub
Sub УдалитьСтрокиСхем(control As IRibbonControl)
    If ActiveCell.row < Range("т_Схемы").row Then
        Exit Sub
    End If
    On Error GoTo ddd
    If MsgBox("Удалить выделенные строки?", vbYesNo + vbQuestion) = vbYes Then
        Selection.Cells.EntireRow.Delete
        ОчисткаПапкиДокументов "Исп.схемы", "1_Схемы", "т_Схемы[id]"
    End If
    Exit Sub
ddd:
    MsgBox "Выделите непрерывный диапазон ячеек"
End Sub

Sub добавить_строку_в_базу_протоколов(control As IRibbonControl)
    Dim rcount, lLastRow, id_act, n As Variant
    If ActiveCell.row < Range("т_Протоколы").row Then
        Exit Sub
    End If
    Application.ScreenUpdating = False

    rcount = Range("т_Протоколы").Rows.Count
    lLastRow = Range("т_Протоколы").row + rcount - 1
    id_act = [max(т_Протоколы[id])] + 1

    If ActiveCell.row > lLastRow Then
        Cells(lLastRow, Range("т_Протоколы[Тип документа]").column).Select
    End If
    n = Selection.row    'номер выделенной строки
    If lLastRow <= n Then
        ActiveSheet.ListObjects("т_Протоколы").ListRows.Add AlwaysInsert:=False
        ActiveCell.Offset(1, 0).Select
        Cells(lLastRow + 1, Range("т_Протоколы[id]").column).value = id_act
    Else
        Rows(Selection.row + 1).Resize(1).Insert
        ActiveCell.Offset(1, 0).Select
        Cells(Selection.row, Range("т_Протоколы[id]").column).value = id_act
    End If

    ' Создание новой папки и гиперссылки
    Dim NewFolderPath As String
    Dim newRow      As Long
    newRow = ActiveCell.row

    If Len(Dir(ThisWorkbook.Path & "\2_Протоколы\", vbDirectory)) = 0 Then
        MkDir ThisWorkbook.Path & "\2_Протоколы\"
    End If

    ' Задаем путь для новой папки
    NewFolderPath = ThisWorkbook.Path & "\2_Протоколы\" & id_act

    ' Создаем новую папку, если она не существует
    If Len(Dir(NewFolderPath, vbDirectory)) = 0 Then
        MkDir NewFolderPath
    End If

    ' Добавляем гиперссылку на новую папку в столбец т_Схемы[id]
    Cells(newRow, Range("т_Протоколы[id]").column).Hyperlinks.Add _
            Anchor:=Cells(newRow, Range("т_Схемы[id]").column), _
            Address:=NewFolderPath, _
            TextToDisplay:="Открыть папку"



    Application.ScreenUpdating = True
End Sub
Sub УдалитьСтрокиПротоколов(control As IRibbonControl)
    If ActiveCell.row < Range("т_Протоколы").row Then
        Exit Sub
    End If
    On Error GoTo ddd
    If MsgBox("Удалить выделенные строки?", vbYesNo + vbQuestion) = vbYes Then
        Selection.Cells.EntireRow.Delete
        ОчисткаПапкиДокументов "Протоколы", "2_Протоколы", "т_Протоколы[id]"
    End If
    Exit Sub
ddd:
    MsgBox "Выделите непрерывный диапазон ячеек"
End Sub
Sub testttt1()
    ОчисткаПапкиДокументов "Материалы", "3_Материалы", "т_Материалы[id материала]"
    'ОчисткаПапкиДокументов "Протоколы", "2_Протоколы", "т_Протоколы[id]"
End Sub
Sub ОчисткаПапкиДокументов(НазваниеЛиста As String, НазваниеПапки As String, Столбец_id As String)
    Dim ws          As Worksheet
    Dim cell        As Range
    Dim folderPath  As String
    Dim Dict        As Object
    Dim subFolder   As Object
    Dim fso         As Object
    Dim folder      As Object

    On Error GoTo ErrorHandler    ' Обработка ошибок

    ' Попытка установить указатель на лист с заданным именем
    Set ws = ThisWorkbook.Sheets(НазваниеЛиста)

    ' Создание экземпляров необходимых объектов
    Set Dict = CreateObject("Scripting.Dictionary")
    Set fso = CreateObject("Scripting.FileSystemObject")

    ' Определяем путь к основной папке
    folderPath = ThisWorkbook.Path & "\" & НазваниеПапки
    ' MsgBox folderPath
    ' Считываем значения из столбца "[id]" в словарь
    For Each cell In ws.Range(Столбец_id).Cells

        If Not IsEmpty(cell.value) Then
            Dict(CStr(cell.value)) = True
        End If
    Next cell


    ' Проверяем и удаляем подкаталоги, если их нет в словаре
    If fso.FolderExists(folderPath) Then
        Set folder = fso.GetFolder(folderPath)
        For Each subFolder In folder.Subfolders

            If Not Dict.Exists(subFolder.Name) Then
                fso.DeleteFolder subFolder.Path, True
            End If
        Next subFolder
    End If

    'MsgBox "Очистка папки завершена!", vbInformation

    Exit Sub

ErrorHandler:
    MsgBox "Произошла ошибка: " & Err.Description, vbCritical
End Sub
Sub дубликат_строки()
    ' Снятие защиты с листа
    Лист3.Unprotect

    ' Объявление переменных
    Dim rcount As Long, lLastRow As Long, id_act As Variant, n As Long
    Dim автоназваниеРаботCol As Long, итоговыйНомерАктCol As Long
    Dim i As Long, curCol As Long

    ' Проверка, не находится ли текущая активная ячейка выше начала таблицы
    If ActiveCell.row < Range("т_База_актов").row Then
        Exit Sub
    End If

    Application.ScreenUpdating = False

    ' Получение количества строк в таблице и последней строки таблицы
    rcount = Range("т_База_актов").Rows.Count
    lLastRow = Range("т_База_актов").row + rcount - 1

    ' Генерация нового ID
    'id_act = [max(т_База_актов[id])] + 1
    id_act = MaxIdAct + 1
    MsgBox MaxIdAct

    ' Найти столбцы "Автоназвание работ" и "Итоговый номер акта"
    автоназваниеРаботCol = 0
    итоговыйНомерАктCol = 0

    For curCol = 1 To Range("т_База_актов").columns.Count
        If Cells(Range("т_База_актов").row, curCol).value = "Автоназвание работ" Then
            автоназваниеРаботCol = curCol
        ElseIf Cells(Range("т_База_актов").row, curCol).value = "Итоговый номер акта" Then
            итоговыйНомерАктCol = curCol
        End If
    Next curCol

    ' Проверка, находится ли активная ячейка ниже последней строки таблицы
    If ActiveCell.row > lLastRow Then
    Else
        ActiveCell.EntireRow.Insert Shift:=xlDown, CopyOrigin:=xlFormatFromRightOrBelow
        For n = 1 To Range("т_База_актов").columns.Count
            If n <> автоназваниеРаботCol And n <> итоговыйНомерАктCol Then
                Cells(ActiveCell.row, n).formula = Cells(ActiveCell.row + 1, n).formula
            End If
        Next n
        Cells(ActiveCell.row + 1, Range("т_База_актов").column).value = id_act
    End If
    Cells(ActiveCell.row + 1, ActiveCell.column).Select
    ' Настройка нового ID для последней строки
    'Range("т_База_актов").Resize(rcount + 1, 1)(rcount + 1, 1).Value = id_act

    ' Очистка буфера обмена
    Application.CutCopyMode = False

    Application.ScreenUpdating = True

    RenumberIDsAndUpdateAOUK
    ' Защита листа
    protect_Acts
End Sub

Sub RenumberIDsAndUpdateAOUK()
    ' Перенумерация id актов
    Dim ws          As Worksheet
    Dim lo          As ListObject
    Dim idRange     As Range
    Dim aoukRange   As Range
    Dim Ids()       As Variant
    Dim newIDs()    As Variant
    Dim idDict      As Object
    Dim cell        As Range
    Dim i           As Long
    Dim id          As Long
    Dim newId       As Long

    Лист3.Unprotect


    ' Указать имя листа
    Set ws = ThisWorkbook.Sheets("База актов")

    Set lo = ws.ListObjects("т_База_актов")    ' Убедитесь, что имя таблицы правильное

    ' Проверяем, есть ли фильтры и снимаем их
    If lo.AutoFilter.FilterMode Then
        Dim response As VbMsgBoxResult
        response = MsgBox("Внимание: все фильтры на листе 'Акты' будут сняты. Продолжить?", vbExclamation + vbYesNo)
        If response = vbNo Then
            Exit Sub    ' Выход из процедуры, если пользователь выбирает "Нет"
        End If
        lo.AutoFilter.ShowAllData
    End If

    ProcessAOUKColumn

    ' Задать диапазоны столбцов id и АООК
    Set idRange = ws.Range("т_База_актов[id]")
    Set aoukRange = ws.Range("т_База_актов[АООК]")

    ' Считать значения id в массив
    Ids = idRange.value

    ' Создать массив для новых id
    ReDim newIDs(1 To UBound(Ids, 1), 1 To 1)

    ' Создать словарь для сопоставления старых и новых id
    Set idDict = CreateObject("Scripting.Dictionary")

    ' Перенумерация id
    For i = 1 To UBound(Ids, 1)
        id = Ids(i, 1)
        newId = i
        idDict(id) = newId
        newIDs(i, 1) = newId
    Next i

    ' Обновить значения id в столбце A
    idRange.value = newIDs

    ' Обновить идентификаторы в столбце АООК
    For Each cell In aoukRange
        aoukIDs = Split(cell.value, ",")
        newAoukIDs = ""
        For j = LBound(aoukIDs) To UBound(aoukIDs)
            id = Trim(aoukIDs(j))
            If Len(id) > 0 Then        ' Пропускаем пустые строки, если есть
                If idDict.Exists(id) Then
                    newAoukIDs = newAoukIDs & idDict(id) & ","
                End If
            End If
        Next j
        ' Удалить лишнюю запятую
        If Right(newAoukIDs, 1) = "," Then
            newAoukIDs = Left(newAoukIDs, Len(newAoukIDs) - 1)
        End If
        cell.value = newAoukIDs
    Next cell

    ProcessAOUKColumn
    protect_Acts
    'MsgBox "Перенумерация завершена и столбец АООК обновлён", vbInformation
End Sub

Sub ProcessAOUKColumn()
    Dim ws          As Worksheet
    Dim aoukRange   As Range
    Dim cell        As Range
    Dim aoukIDs     As Variant
    Dim processedAouk As String

    ' Указать имя листа, где находится столбец АООК
    Set ws = ThisWorkbook.Sheets("База актов")

    ' Задать диапазон столбца АООК
    Set aoukRange = ws.Range("т_База_актов[АООК]")

    ' Обработать каждую ячейку в столбце АООК
    For Each cell In aoukRange
        ' Инициализировать итоговую строку
        processedAouk = ""

        ' Считать значения АООК из ячейки и разбить их на массив
        aoukIDs = Split(cell.value, ",")

        ' Обработать каждый элемент массива
        For i = LBound(aoukIDs) To UBound(aoukIDs)
            ' Убрать пробелы, если есть
            aoukIDs(i) = Trim(aoukIDs(i))
            ' Добавить элемент в итоговую строку, если он не пустой
            If aoukIDs(i) <> "" Then
                If processedAouk <> "" Then
                    processedAouk = processedAouk & ", "
                End If
                processedAouk = processedAouk & aoukIDs(i)
            End If
        Next i

        ' Записать обработанное значение обратно в ячейку
        cell.value = processedAouk
    Next cell

End Sub


Sub Дубль_акта(control As IRibbonControl)
    Dim ws          As Worksheet
    Dim lo          As ListObject
    Dim wasFiltered As Boolean
    Dim rcount, lLastRow, id_act, n As Variant
    Dim response    As VbMsgBoxResult

    Set ws = ThisWorkbook.Worksheets("База актов")
    Set lo = ws.ListObjects("т_База_актов")
    wasFiltered = lo.AutoFilter.FilterMode

    ws.Unprotect
    Application.ScreenUpdating = False

    ' Сохранение и снятие фильтра
    If wasFiltered Then

        response = MsgBox("Будут показаны все строки таблицы. Продолжить?", vbYesNo + vbExclamation, "Предупреждение")
        If response = vbYes Then
            lo.Range.AutoFilter Field:=1
        Else
            protect_Acts
            Exit Sub    ' Завершение макроса, если пользователь выбрал "Нет".
        End If
    End If



    Range("т_База_актов").AutoFilter Field:=1


    If ActiveCell.row < Range("т_База_актов").row Then
        Exit Sub
    End If
    Application.ScreenUpdating = False

    rcount = Range("т_База_актов").Rows.Count
    lLastRow = Range("т_База_актов").row + rcount - 1
    id_act = [max(т_База_актов[id])] + 1

    'id_act = MaxIdAct + 1
    'MsgBox MaxIdAct

    If ActiveCell.row > lLastRow Then
        Exit Sub
    End If
    n = Selection.row    'номер выделенной строки
    If lLastRow <= n Then
        ActiveSheet.ListObjects("т_База_актов").ListRows.Add AlwaysInsert:=False
        With ActiveCell.EntireRow
            .Offset(1, 0).Select
            .Copy Rows(.row + 1)
        End With
        Cells(lLastRow + 1, Range("т_База_актов[id]").column).value = id_act
    Else
        With ActiveCell.EntireRow
            .Offset(1, 0).Insert
            .Copy Rows(.row + 1)
        End With
        ActiveCell.Offset(1, 0).Select
        Cells(Selection.row, Range("т_База_актов[id]").column).value = id_act
    End If
    Cells(ActiveCell.row, Range("т_База_актов[Наименование работ]").column).Select

    RenumberIDsAndUpdateAOUK
    protect_Acts
    Application.ScreenUpdating = True
End Sub


Function MaxIdAct()
    Dim ws          As Worksheet
    Dim tbl         As ListObject
    Dim col         As ListColumn
    Dim maxId       As Long
    Dim newId       As Long
    Dim cell        As Range

    ' Указать имя листа, где находится таблица
    Set ws = ThisWorkbook.Sheets("База актов")

    ' Указать имя таблицы
    Set tbl = ws.ListObjects("т_База_актов")

    ' Указать имя столбца ID
    Set col = tbl.ListColumns("id")

    ' Найти максимальный ID независимо от фильтров
    maxId = 0
    For Each cell In col.DataBodyRange
        If IsNumeric(cell.value) Then
            If cell.value > maxId Then
                maxId = cell.value
            End If
        End If
    Next cell

    ' Присвоить новое значение ID (добавить 1 к максимальному ID)
    MaxIdAct = maxId

    ' Вывести новое значение ID (например, в ячейку A1)
    ' MsgBox "New Id Act: " & newId
End Function



Sub Дубль_акта2()
    Dim ws          As Worksheet
    Dim lo          As ListObject
    Dim wasFiltered As Boolean
    Dim rcount, lLastRow, id_act, n As Variant

    Set ws = ThisWorkbook.Worksheets("База актов")
    Set lo = ws.ListObjects("т_База_актов")
    wasFiltered = lo.AutoFilter.FilterMode

    ws.Unprotect
    Application.ScreenUpdating = False

    ' Сохранение и снятие фильтра
    If wasFiltered Then lo.Range.AutoFilter Field:=1

    rcount = lo.ListRows.Count
    lLastRow = lo.HeaderRowRange.row + rcount
    id_act = MaxIdAct + 1

    If ActiveCell.row < lo.HeaderRowRange.row Or ActiveCell.row > lLastRow Then
        Exit Sub
    End If

    n = ActiveCell.row

    If lLastRow <= n Then
        lo.ListRows.Add AlwaysInsert:=False
        With ActiveCell.EntireRow
            .Offset(1, 0).Select
            .Copy Rows(.row + 1)
        End With
        Cells(lLastRow + 1, lo.ListColumns("id").Range.column).value = id_act
    Else
        With ActiveCell.EntireRow
            .Offset(1, 0).Insert
            .Copy Rows(.row + 1)
        End With
        ActiveCell.Offset(1, 0).Select
        Cells(Selection.row, lo.ListColumns("id").Range.column).value = id_act
    End If

    Cells(ActiveCell.row, lo.ListColumns("Наименование работ").Range.column).Select

    RenumberIDsAndUpdateAOUK

    ws.Unprotect
    ' Восстановление фильтра
    If wasFiltered Then lo.Range.AutoFilter Field:=1

    ws.Protect
    Application.ScreenUpdating = True
End Sub
'------------------ проверка корректности дат в актах ---------------
Function CheckDates() As Boolean
    Dim ws          As Worksheet
    Dim tbl         As ListObject
    Dim row         As ListRow
    Dim startDateCol As Integer
    Dim endDateCol  As Integer
    Dim actDateCol  As Integer
    Dim idCol       As Integer
    Dim startDate   As Variant
    Dim endDate     As Variant
    Dim actDate     As Variant
    Dim id          As Variant
    Dim errorMsg    As String
    Dim errorsFound As Boolean

    ' Укажите имя вашего листа
    Set ws = ThisWorkbook.Sheets("База актов")
    ' Укажите имя вашей таблицы
    Set tbl = ws.ListObjects("т_База_актов")

    ' Определяем номера столбцов по их именам
    startDateCol = tbl.ListColumns("Дата начала").Range.column
    endDateCol = tbl.ListColumns("Дата окончания").Range.column
    actDateCol = tbl.ListColumns("Дата акта").Range.column
    idCol = tbl.ListColumns("id").Range.column

    ' Сброс переменных ошибок
    errorMsg = ""
    errorsFound = False

    ' Проходим по каждой строке таблицы
    For Each row In tbl.ListRows
        startDate = row.Range.Cells(1, startDateCol - tbl.Range.Cells(1, 1).column + 1).value
        endDate = row.Range.Cells(1, endDateCol - tbl.Range.Cells(1, 1).column + 1).value
        actDate = row.Range.Cells(1, actDateCol - tbl.Range.Cells(1, 1).column + 1).value
        id = row.Range.Cells(1, idCol - tbl.Range.Cells(1, 1).column + 1).value

        ' Проверка условий дат
        If (Not IsDate(startDate) And startDate > 0) Or _
                (Not IsDate(endDate) And endDate > 0) Or _
                (Not IsDate(actDate) And actDate > 0) Then
            errorMsg = "Ошибка в формате даты в строке с ID: " & id
            errorsFound = True
            ' Выделяем ячейку с ошибкой
            row.Range.Cells(1, actDateCol - tbl.Range.Cells(1, 1).column + 1).Select
            Exit For
        End If

        If startDate > 0 And endDate > 0 And startDate > endDate Then
            errorMsg = "Дата начала больше даты окончания в строке с ID: " & id
            errorsFound = True
            ' Выделяем ячейку с ошибкой
            row.Range.Cells(1, startDateCol - tbl.Range.Cells(1, 1).column + 1).Select
            Exit For
        End If

        If (actDate > 0 And startDate > 0 And actDate < startDate) _
                Or (actDate > 0 And endDate > 0 And actDate < endDate) Then
            errorMsg = "Ошибка в дате акта в строке с ID: " & id
            errorsFound = True
            ' Выделяем ячейку с ошибкой
            row.Range.Cells(1, actDateCol - tbl.Range.Cells(1, 1).column + 1).Select
            Exit For
        End If
    Next row
    protect_Acts
    ' Если найдены ошибки, выводим сообщение
    CheckDates = errorsFound
    If errorsFound Then
        MsgBox errorMsg, vbExclamation, "Ошибка данных"
    Else
        'MsgBox "Все данные корректны.", vbInformation, "Проверка завершена"
    End If
End Function
'----------------- функция проверки корректности дат в одной строке при создании актов ----------------
Function CheckDatesRow(row As Range) As Boolean
    Dim ws          As Worksheet
    Dim tbl         As ListObject
    'Dim row         As ListRow
    Dim startDateCol As Integer
    Dim endDateCol  As Integer
    Dim actDateCol  As Integer
    Dim idCol       As Integer
    Dim startDate   As Variant
    Dim endDate     As Variant
    Dim actDate     As Variant
    Dim id          As Variant
    Dim errorMsg    As String
    Dim errorsFound As Boolean

    ' Укажите имя вашего листа
    Set ws = ThisWorkbook.Sheets("База актов")
    ' Укажите имя вашей таблицы
    Set tbl = ws.ListObjects("т_База_актов")

    ' Определяем номера столбцов по их именам
    startDateCol = tbl.ListColumns("Дата начала").Range.column
    endDateCol = tbl.ListColumns("Дата окончания").Range.column
    actDateCol = tbl.ListColumns("Дата акта").Range.column
    idCol = tbl.ListColumns("id").Range.column

    ' Сброс переменных ошибок
    errorMsg = ""
    errorsFound = False

    ' Проходим по каждой строке таблицы
    'For Each row In tbl.ListRows
    startDate = row.Cells(1, startDateCol - tbl.Range.Cells(1, 1).column + 1).value
    endDate = row.Cells(1, endDateCol - tbl.Range.Cells(1, 1).column + 1).value
    actDate = row.Cells(1, actDateCol - tbl.Range.Cells(1, 1).column + 1).value
    id = row.Cells(1, idCol - tbl.Range.Cells(1, 1).column + 1).value

    ' Проверка условий дат
    If (Not IsDate(startDate) And startDate > 0) Or _
            (Not IsDate(endDate) And endDate > 0) Or _
            (Not IsDate(actDate) And actDate > 0) Then
        errorMsg = "Ошибка в формате даты в акте id: " & id & vbCrLf & vbCrLf & "Этот акт не будет создан."
        errorsFound = True
        ' Выделяем ячейку с ошибкой
        row.Cells(1, actDateCol - tbl.Range.Cells(1, 1).column + 1).Select
        'Exit For
    End If

    If startDate > 0 And endDate > 0 And startDate > endDate Then
        errorMsg = "Дата начала больше даты окончания в акте id: " & id & vbCrLf & vbCrLf & "Этот акт не будет создан."
        errorsFound = True
        ' Выделяем ячейку с ошибкой
        row.Cells(1, startDateCol - tbl.Range.Cells(1, 1).column + 1).Select
        'Exit For
    End If

    If (actDate > 0 And startDate > 0 And actDate < startDate) _
            Or (actDate > 0 And endDate > 0 And actDate < endDate) Then
        errorMsg = "Ошибка в дате акта id: " & id & vbCrLf & vbCrLf & "Этот акт не будет создан."
        errorsFound = True
        ' Выделяем ячейку с ошибкой
        row.Cells(1, actDateCol - tbl.Range.Cells(1, 1).column + 1).Select
        'Exit For
    End If
    'Next row
    'protect_Acts
    ' Если найдены ошибки, выводим сообщение
    CheckDatesRow = errorsFound
    If errorsFound Then
        MsgBox errorMsg, vbExclamation, "Ошибка в датах"
    Else
        'MsgBox "Все данные корректны.", vbInformation, "Проверка завершена"
    End If
End Function


