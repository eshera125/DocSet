Attribute VB_Name = "modAddCustomTemplate"
Option Explicit

Sub СоздатьНовыйШаблон()
    Dim ws          As Worksheet
    Dim newSheet    As Worksheet
    Dim tableName   As String
    Dim shortName   As String
    Dim fullName    As String
    Dim шаблоныАктов As ListObject
    Dim новаяСтрока As ListRow

    ' Запрос краткого имени
    shortName = InputBox("Укажите шифр нового акта, без пробелов. (Например, АОСР)", "Шифр акта")
    ' Проверка на наличие пробелов
    If InStr(shortName, " ") > 0 Then
        MsgBox "Короткое название не должно содержать пробелы. Пожалуйста, попробуйте снова."
        Exit Sub
    End If

    If shortName = "" Then
        MsgBox "Шифр не задан. Шаблон не создан."
        Exit Sub
    End If

    ' Запрос полного имени
    fullName = InputBox("Укажите полное название акта", "Название акта")

    If fullName = "" Then
        MsgBox "Имя не задано. Шаблон не создан."
        Exit Sub
    End If


    ' Установка имени листа, после которого нужно копировать
    Set ws = ThisWorkbook.Sheets("Шаблон")

    ' Копирование листа
    ws.Copy After:=ws


    ' Получение ссылки на новый скопированный лист
    Set newSheet = ThisWorkbook.Sheets("Шаблон (2)")
    newSheet.visible = True
    newSheet.Activate
    ' Переименование листа
    On Error Resume Next
    newSheet.Name = shortName
    If Err.Number <> 0 Then
        MsgBox "Ошибка переименования листа. Убедитесь, что имя уникально и не содержит недопустимых символов."
        Application.DisplayAlerts = False
        newSheet.Delete
        Exit Sub
    End If
    On Error GoTo 0

    ' Переименование таблицы
    tableName = "допакт_" & shortName    ' Используем короткое имя и для именования таблицы
    On Error Resume Next
    If newSheet.ListObjects.Count > 0 Then
        newSheet.ListObjects(1).Name = tableName
    End If
    On Error GoTo 0

    ' Установка полного названия в ячейку A1
    newSheet.Range("A1").value = fullName

    ' Получение доступа к таблице "т_ШаблоныАктов"
    On Error Resume Next
    Set шаблоныАктов = ThisWorkbook.Sheets("Настройки").ListObjects("т_ШаблоныАктов")
    On Error GoTo 0

    ' Проверка, что таблица найдена
    If Not шаблоныАктов Is Nothing Then
        ' Добавление новой строки
        Set новаяСтрока = шаблоныАктов.ListRows.Add

        ' Запись значений в столбцы таблицы
        новаяСтрока.Range(1, шаблоныАктов.ListColumns("Шифр").Index).value = shortName
        новаяСтрока.Range(1, шаблоныАктов.ListColumns("Название акта").Index).value = fullName
        MsgBox "Новый шаблон '" & shortName & "' создан. Положите шаблон в формате .docx в папку [Шаблоны]."
    Else
        MsgBox "Таблица 'т_ШаблоныАктов' не найдена на указанном листе."
    End If
End Sub
Sub добавить_строку_в_шаблон(control As IRibbonControl)
    Dim rcount      As Variant
    Dim lLastRow    As Variant
    Dim id_act      As Variant
    Dim n           As Variant
    Лист3.Unprotect
    Dim targetTable As ListObject

    Set targetTable = ActiveSheet.ListObjects(1)

    If ActiveCell.row < targetTable.Range.row Then
        Exit Sub
    End If
    Application.ScreenUpdating = False

    rcount = targetTable.ListRows.Count
    lLastRow = targetTable.Range.row + rcount
    id_act = WorksheetFunction.Max(targetTable.ListColumns("id").DataBodyRange) + 1

    n = Selection.row    ' номер выделенной строки

    If lLastRow <= n Then
        targetTable.ListRows.Add AlwaysInsert:=False
        ActiveCell.Offset(1, 0).Select
        Cells(lLastRow + 1, targetTable.ListColumns("id").Range.column).value = id_act
    Else
        Rows(n + 1).Resize(1).Insert
        ActiveCell.Offset(1, 0).Select
        Cells(n + 1, targetTable.ListColumns("id").Range.column).value = id_act
    End If

    Application.ScreenUpdating = True
End Sub
Sub удалить_строку_из_шаблона(control As IRibbonControl)
    Dim tbl         As ListObject
    Dim sht         As Worksheet

    ' Используем активный лист
    Set sht = ActiveSheet

    ' Проверяем, есть ли таблицы на активном листе
    If sht.ListObjects.Count = 0 Then
        MsgBox "На активном листе нет таблиц."
        Exit Sub
    End If

    ' Работать с первой таблицей на листе
    Set tbl = sht.ListObjects(1)

    ' Проверка, находится ли активная ячейка в таблице
    If ActiveCell.row < tbl.Range.row Then
        Exit Sub
    End If

    On Error GoTo ddd
    If MsgBox("Удалить выделенные строки?", vbYesNo + vbQuestion) = vbYes Then
        Selection.EntireRow.Delete
    End If
    Exit Sub

ddd:
    MsgBox "Выделите непрерывный диапазон ячеек"
End Sub

Sub добавить_строку_шаблона_в_таблицу_акты(control As IRibbonControl)
    Dim ws          As Worksheet
    Dim tbl         As ListObject
    Dim название_акта As String
    Dim дата_акта   As Date
    Dim тип_акта    As String
    Dim rowNum      As Long
    Dim colNum      As Long
    Dim idCol       As Long

    Set ws = ThisWorkbook.ActiveSheet
    Set tbl = ws.ListObjects(1)

    ' Проверка, находится ли ActiveCell внутри DataBodyRange
    If Intersect(ActiveCell, tbl.DataBodyRange) Is Nothing Then
        MsgBox "Пожалуйста, поместите курсор на нужную строку внутри таблицы.", vbExclamation, "Ошибка"
        Exit Sub
    End If

    ' Получаем номер выделенной строки
    rowNum = ActiveCell.row - tbl.HeaderRowRange.row

    ' Получаем номер столбца для столбца "id"
    'idCol = tbl.ListColumns("Название_работ").Index

    название_акта = "[" & tbl.DataBodyRange(rowNum, tbl.ListColumns("id").Index).value & "]_" & _
            tbl.DataBodyRange(rowNum, tbl.ListColumns("Название_работ").Index).value
    дата_акта = tbl.DataBodyRange(rowNum, tbl.ListColumns("Дата_акта").Index).value

    тип_акта = ws.Name

    ДобавитьПустуюСтроку тип_акта, название_акта, дата_акта

End Sub

Sub ДобавитьПустуюСтроку(тип_акта As String, название_акта As String, дата_акта As Date)
    Dim ws          As Worksheet
    Dim tbl         As ListObject
    Dim newRow      As ListRow
    Dim id_act      As Variant
    Dim idColumn    As ListColumn

    Application.ScreenUpdating = False

    ' Разблокируем лист
    Лист3.Unprotect

    ' Укажите имя листа, содержащего вашу таблицу
    Set ws = ThisWorkbook.Sheets("База актов")    ' Замените на имя вашего листа

    ' Укажите имя вашей таблицы
    Set tbl = ws.ListObjects("т_База_актов")

    ' Добавляем новую пустую строку в конец таблицы
    Set newRow = tbl.ListRows.Add
    'Set idColumn = tbl.ListColumns("id")

    ' Получаем максимальный id и добавляем 1
    id_act = Application.WorksheetFunction.Max(tbl.ListColumns("id").DataBodyRange) + 1

    ' Устанавливаем значение id в новую строку
    newRow.Range(tbl.ListColumns("id").Index).value = id_act
    newRow.Range(tbl.ListColumns("Тип").Index).value = тип_акта
    newRow.Range(tbl.ListColumns("Наименование работ").Index).value = название_акта
    newRow.Range(tbl.ListColumns("Дата акта").Index).value = дата_акта

    protect_Acts

    Application.ScreenUpdating = True

End Sub
