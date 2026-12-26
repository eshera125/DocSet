Attribute VB_Name = "modMaterials"
Option Explicit
Option Private Module
Public Sub protect_Materials()
    ReadOptions
    Лист4.Unprotect
    
    If НАСТР_блокировка_Материалов = "да" Then
    
    Лист4.Rows("3:3").Locked = True
    
    ' Блокируем столбцы по именам заголовков
    LockColumnsByHeader Лист4, "т_Материалы", Array("id материала")

    Лист4.Protect DrawingObjects:=False, Contents:=True, Scenarios:= _
            False, AllowFormattingCells:=True, AllowFormattingColumns:=True, _
            AllowFormattingRows:=True, AllowInsertingRows:=True, _
            AllowInsertingHyperlinks:=True, AllowDeletingRows:=True, AllowSorting:= _
            True, AllowFiltering:=True, AllowUsingPivotTables:=True
            
    End If
    
End Sub
Public Sub добавить_сертификат(control As IRibbonControl)
    Dim sel         As String
    Лист4.Unprotect
    Application.ScreenUpdating = False
    Dim материал    As Range
    Dim newRow      As Long

    ' Установка исходных значений
    Set материал = Cells(Selection.row, Range("т_Материалы[id материала]").column)
    Dim material_category As String
    Dim material_name As String
    Dim material_date As Date

    material_category = Cells(Selection.row, Range("т_Материалы[Категория]").column).value
    material_name = Cells(Selection.row, Range("т_Материалы[Название материала]").column).value
    material_date = Cells(Selection.row, Range("т_Материалы[Дата поступления]").column).value

    ' Вставка новой строки
    Rows(Selection.row + 1).Resize(1).Insert
    newRow = Selection.row + 1

    ' Копирование ячейки вместе с гиперссылкой
    Cells(newRow, Range("т_Материалы[id материала]").column).value = материал.value
    материал.Copy
    Cells(newRow, Range("т_Материалы[id материала]").column).PasteSpecial

    ' Заполнение других данных в новой строке
    Cells(newRow, Range("т_Материалы[Категория]").column).value = material_category
    Cells(newRow, Range("т_Материалы[Название материала]").column).value = material_name
    If material_date = 0 Then
        Cells(newRow, Range("т_Материалы[Дата поступления]").column).value = ""
    Else
        Cells(newRow, Range("т_Материалы[Дата поступления]").column).value = material_date
    End If

    ' Выбор ячейки "Тип документа" в новой строке
    Cells(newRow, Range("т_Материалы[Тип документа]").column).Select

    ' Применение условного формата и защита листа
    sel = ActiveCell.Address
    условное_форм sel
    protect_Materials
    Application.ScreenUpdating = True
End Sub

Public Sub добавить_сертификат_old()
    Dim sel         As String
    Лист4.Unprotect
    Application.ScreenUpdating = False
    Dim material_id As Long
    Dim material_category As String
    Dim material_name As String
    Dim material_date As Date

    material_id = Cells(Selection.row, Range("т_Материалы[id материала]").column).value
    material_category = Cells(Selection.row, Range("т_Материалы[Категория]").column).value
    material_name = Cells(Selection.row, Range("т_Материалы[Название материала]").column).value
    material_date = Cells(Selection.row, Range("т_Материалы[Дата поступления]").column).value

    Rows(Selection.row + 1).Resize(1).Insert
    ActiveCell.Offset(1, 0).Select

    Cells(Selection.row, Range("т_Материалы[id материала]").column).value = material_id
    Cells(Selection.row, Range("т_Материалы[Категория]").column).value = material_category
    Cells(Selection.row, Range("т_Материалы[Название материала]").column).value = material_name
    If material_date = 0 Then
        Cells(Selection.row, Range("т_Материалы[Дата поступления]").column).value = ""
    Else
        Cells(Selection.row, Range("т_Материалы[Дата поступления]").column).value = material_date
    End If
    Cells(Selection.row, Range("т_Материалы[Тип документа]").column).Select

    sel = ActiveCell.Address
    условное_форм sel
    protect_Materials
    Application.ScreenUpdating = True

End Sub

Public Sub УдалитьСтроки(control As IRibbonControl)
    Dim sel         As String
    Лист4.Unprotect
    sel = ActiveCell.Address
    On Error GoTo ddd
    If MsgBox("Удалить выделенные строки?", vbYesNo + vbQuestion) = vbYes Then
        Selection.Cells.EntireRow.Delete
        ОчисткаПапкиДокументов "Материалы", "3_Материалы", "т_Материалы[id материала]"
        'ОчисткаПапкиДокументов "Исп.схемы", "1_Схемы", "т_Схемы[id]"
        'условное_форм
    End If
    условное_форм sel
    protect_Materials
    Exit Sub
ddd:
    MsgBox "Выделите непрерывный диапазон ячеек"
End Sub

Public Sub добавить_материал_old()
    Лист4.Activate
    Application.ScreenUpdating = False
    Лист4.Unprotect

    Dim sel         As String
    Dim newId       As Long
    Dim lLastRow    As Long
    Dim tbl         As ListObject
    Dim newRow      As ListRow
    Dim newRowRange As Variant

    ' Предполагается, что таблица "т_Материалы" находится на Лист4
    Dim ws          As Worksheet
    Set ws = Лист4
    Set tbl = ws.ListObjects("т_Материалы")

    ' Найдем последнюю строку в таблице
    '    lLastRow = tbl.ListRows.Count
    '    MsgBox lLastRow

    lLastRow = Range("т_Материалы").row + Range("т_Материалы").Rows.Count - 1

    '    MsgBox lLastRow
    If ActiveCell.row > lLastRow Then
        Cells(lLastRow, Range("т_Материалы[Название материала]").column).Select
    End If

    ' Переходим к последней строке таблицы, если активная ячейка ниже последней строки таблицы
    If ActiveCell.row > tbl.Range.Rows(lLastRow).row Then
        Cells(tbl.Range.Rows(lLastRow).row, tbl.ListColumns("Название материала").Index).Select
    End If

    ' Получаем новый ID для материала
    newId = Application.WorksheetFunction.Max(tbl.ListColumns("id материала").Range) + 1

nextcell:
    ' Проверка на дубли ID и поиск ячейки для вставки новой строки
    If Cells(Selection.row, tbl.ListColumns("id материала").Index).value = Cells(Selection.row + 1, tbl.ListColumns("id материала").Index).value _
            And Cells(Selection.row, tbl.ListColumns("id материала").Index).value <> "" Then
        ActiveCell.Offset(1, 0).Select
        GoTo nextcell
    Else
        ' Добавление новой строки в таблицу
        Dim isInsideTable As Boolean
        isInsideTable = Not Intersect(ActiveCell, tbl.Range) Is Nothing

        If isInsideTable Then
            ' Если активная ячейка внутри таблицы, добавляем строку под активной ячейкой
            Dim activeRowIndex As Long
            activeRowIndex = ActiveCell.row - tbl.HeaderRowRange.row
            Set newRow = tbl.ListRows.Add(activeRowIndex + 1)
            ActiveCell.Offset(1, 0).Select
        Else
            ' Если активная ячейка вне таблицы, добавляем строку в конец таблицы
            Set newRow = tbl.ListRows.Add
        End If
    End If

    ' Создание новой папки и гиперссылки
    Dim NewFolderPath As String
    newRowRange = newRow.Range.row

    If Len(Dir(ThisWorkbook.Path & "\3_Материалы\", vbDirectory)) = 0 Then
        MkDir ThisWorkbook.Path & "\3_Материалы\"
    End If

    ' Задаем путь для новой папки
    NewFolderPath = ThisWorkbook.Path & "\3_Материалы\" & newId

    ' Создаем новую папку, если она не существует
    If Len(Dir(NewFolderPath, vbDirectory)) = 0 Then
        MkDir NewFolderPath
    End If

    ' Добавляем гиперссылку на новую папку в столбец "id материала"
    ws.Hyperlinks.Add Anchor:=Cells(newRowRange, tbl.ListColumns("id материала").Index), _
            Address:=NewFolderPath, _
            TextToDisplay:=CStr(newId)

    sel = ActiveCell.Address
    ' Здесь должна быть ваша функция условного форматирования
    условное_форм sel

    ' Здесь предполагается, что у вас есть функция для защиты таблицы
    protect_Materials

    Application.ScreenUpdating = True
End Sub
Public Sub добавить_материал(control As IRibbonControl)
    Application.ScreenUpdating = False

    Dim sel         As String
    Dim a, lLastRow As Long
    Dim ws          As Worksheet
    Dim tbl         As ListObject


    Set ws = Лист4
    Set tbl = ws.ListObjects("т_Материалы")

    ws.Unprotect

    lLastRow = Range("т_Материалы").row + Range("т_Материалы").Rows.Count - 1
    If ActiveCell.row > lLastRow Then
        Cells(lLastRow, Range("т_Материалы[Название материала]").column).Select
    End If

    a = [max(т_Материалы[id материала])] + 1

nextcell:
    If Cells(Selection.row, Range("т_Материалы[id материала]").column).value = Cells(Selection.row + 1, Range("т_Материалы[id материала]").column).value _
            And Cells(Selection.row, Range("т_Материалы[id материала]").column).value <> "" Then
        ActiveCell.Offset(1, 0).Select
        GoTo nextcell
    Else
        If tbl.DataBodyRange Is Nothing Then
            Rows(Selection.row).Resize(1).Insert CopyOrigin:=xlFormatFromRightOrBelow
            'ActiveCell.Offset(1, 0).Select
            Cells(Selection.row, Range("т_Материалы[id материала]").column).value = a

        Else
            Rows(Selection.row + 1).Resize(1).Insert CopyOrigin:=xlFormatFromRightOrBelow
            ActiveCell.Offset(1, 0).Select
            Cells(Selection.row, Range("т_Материалы[id материала]").column).value = a

        End If

    End If

    ' Создание новой папки и гиперссылки
    Dim NewFolderPath As String
    Dim newRow      As Long
    newRow = ActiveCell.row

    If Len(Dir(ThisWorkbook.Path & "\3_Материалы\", vbDirectory)) = 0 Then
        MkDir ThisWorkbook.Path & "\3_Материалы\"
    End If

    ' Задаем путь для новой папки
    NewFolderPath = ThisWorkbook.Path & "\3_Материалы\" & a

    ' Создаем новую папку, если она не существует
    If Len(Dir(NewFolderPath, vbDirectory)) = 0 Then
        MkDir NewFolderPath
    End If

    ' Добавляем гиперссылку на новую папку в столбец т_Схемы[id]
    Cells(newRow, Range("т_Материалы[id материала]").column).Hyperlinks.Add _
            Anchor:=Cells(newRow, Range("т_Материалы[id материала]").column), _
            Address:=NewFolderPath, _
            TextToDisplay:="Открыть папку"


    sel = ActiveCell.Address
    условное_форм sel
    protect_Materials
    Application.ScreenUpdating = True
End Sub
Private Sub условное_форм(ByVal sel As String)    'условное форматирование на вкладке "Материалы"

    Cells.FormatConditions.Delete

    Range("т_Материалы").Select
    'Selection.FormatConditions.Add Type:=xlExpression, Formula1:="=--($A4=$A3)"
    Selection.FormatConditions.Add Type:=xlExpression, Formula1:="=--(RC1=R[-1]C1)"
    Selection.FormatConditions(Selection.FormatConditions.Count).SetFirstPriority
    With Selection.FormatConditions(1).Borders(xlTop)
        .LineStyle = xlContinuous
        .ThemeColor = 5
        .TintAndShade = 0.799951170384838
        .Weight = xlThin
    End With
    Selection.FormatConditions(1).StopIfTrue = False
    Range(sel).Select
End Sub
Public Sub УФ_материалы()
    Cells.FormatConditions.Delete
    Range("т_Материалы").Select
    'Selection.FormatConditions.Add Type:=xlExpression, Formula1:="=--($A4=$A3)"
    Selection.FormatConditions.Add Type:=xlExpression, Formula1:="=--(RC1=R[-1]C1)"
    Selection.FormatConditions(Selection.FormatConditions.Count).SetFirstPriority
    With Selection.FormatConditions(1).Borders(xlTop)
        .LineStyle = xlContinuous
        .ThemeColor = 5
        .TintAndShade = 0.799951170384838
        .Weight = xlThin
    End With
    Selection.FormatConditions(1).StopIfTrue = False
End Sub




