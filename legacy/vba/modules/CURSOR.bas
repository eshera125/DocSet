Attribute VB_Name = "CURSOR"
' Определяем видимость Кнопки 1
Sub IsButton1Visible(control As IRibbonControl, ByRef visible)
    visible = (ActiveSheet.Name = "База актов")
End Sub

' Определяем видимость Кнопки 2
Sub IsButton2Visible(control As IRibbonControl, ByRef visible)
    visible = (ActiveSheet.Name = "Материалы")
End Sub

' Определяем видимость Кнопки 3
Sub IsButton3Visible(control As IRibbonControl, ByRef visible)
    Dim wsSettings As Worksheet
    Dim tbl As ListObject
    Dim sheetName As String
    Dim i As Long
    Dim found As Boolean
    
    ' Получаем ссылку на лист "Настройки"
    On Error Resume Next
    Set wsSettings = ThisWorkbook.Sheets("Настройки")
    On Error GoTo 0
    
    ' Проверяем, существует ли лист "Настройки"
    If wsSettings Is Nothing Then
        visible = False
        Exit Sub
    End If
    
    ' Получаем ссылку на таблицу "т_ШаблоныАктов"
    On Error Resume Next
    Set tbl = wsSettings.ListObjects("т_ШаблоныАктов")
    On Error GoTo 0
    
    ' Проверяем, существует ли таблица "т_ШаблоныАктов"
    If tbl Is Nothing Then
        visible = False
        Exit Sub
    End If
    
    ' Получаем имя активного листа
    sheetName = ActiveSheet.Name
    
    ' Поиск активного листа в столбце "Шифр"
    found = False
    For i = 1 To tbl.ListRows.Count
        If Trim(tbl.ListColumns("Шифр").DataBodyRange(i).value) = sheetName Then
            found = True
            Exit For
        End If
    Next i
    
    ' Устанавливаем видимость кнопки
    visible = found
End Sub
' Определяем видимость Кнопки 4
Sub IsButton4Visible(control As IRibbonControl, ByRef visible)
    visible = (ActiveSheet.Name = "Исп.схемы")
End Sub
' Определяем видимость Кнопки 5
Sub IsButton5Visible(control As IRibbonControl, ByRef visible)
    visible = (ActiveSheet.Name = "Протоколы")
End Sub


' Функция для получения состояния кнопки
Sub GetSheet1Visibility_Настройки(control As IRibbonControl, ByRef returnedVal)
    ' Проверяем, отображается ли лист "Лист1"
    If SheetExists("Настройки") Then
        returnedVal = Not Sheets("Настройки").visible = xlSheetHidden
    Else
        returnedVal = False ' Если листа нет, кнопка не нажата
    End If
End Sub

' Функция для получения состояния кнопки
Sub GetSheet1Visibility_НТД(control As IRibbonControl, ByRef returnedVal)
    ' Проверяем, отображается ли лист "Лист1"
    If SheetExists("НТД") Then
        returnedVal = Not Sheets("НТД").visible = xlSheetHidden
    Else
        returnedVal = False ' Если листа нет, кнопка не нажата
    End If
End Sub
' Функция для получения состояния кнопки
Sub GetSheet1Visibility_Доп_акты(control As IRibbonControl, ByRef returnedVal)
    ' Проверяем, отображается ли лист "Лист1"
    If SheetExists("АГИ") Then
        returnedVal = Not Sheets("АГИ").visible = xlSheetHidden
    Else
        returnedVal = False ' Если листа нет, кнопка не нажата
    End If
End Sub
' Функция для получения состояния кнопки
Sub GetSheet1Visibility_Реквизиты(control As IRibbonControl, ByRef returnedVal)
    ' Проверяем, отображается ли лист "Лист1"
    If SheetExists("Реквизиты") Then
        returnedVal = Not Sheets("Реквизиты").visible = xlSheetHidden
    Else
        returnedVal = False ' Если листа нет, кнопка не нажата
    End If
End Sub
' Функция для получения состояния кнопки
Sub GetSheet1Visibility_Помощь(control As IRibbonControl, ByRef returnedVal)
    ' Проверяем, отображается ли лист "Лист1"
    If SheetExists("I") Then
        returnedVal = Not Sheets("I").visible = xlSheetHidden
    Else
        returnedVal = False ' Если листа нет, кнопка не нажата
    End If
End Sub
' Функция для получения состояния кнопки
Sub GetSheet1Visibility_Реестр_ИД(control As IRibbonControl, ByRef returnedVal)
    ' Проверяем, отображается ли лист "Лист1"
    If SheetExists("Реестр ИД") Then
        returnedVal = Not Sheets("Реестр ИД").visible = xlSheetHidden
    Else
        returnedVal = False ' Если листа нет, кнопка не нажата
    End If
End Sub
' Функция для получения состояния кнопки
Sub GetSheet1Visibility_Люди(control As IRibbonControl, ByRef returnedVal)
    ' Проверяем, отображается ли лист "Лист1"
    If SheetExists("Люди") Then
        returnedVal = Not Sheets("Люди").visible = xlSheetHidden
    Else
        returnedVal = False ' Если листа нет, кнопка не нажата
    End If
End Sub
' Функция для получения состояния кнопки
Sub GetSheet1Visibility_ЖВК(control As IRibbonControl, ByRef returnedVal)
    ' Проверяем, отображается ли лист "Лист1"
    If SheetExists("ЖВК") Then
        returnedVal = Not Sheets("ЖВК").visible = xlSheetHidden
    Else
        returnedVal = False ' Если листа нет, кнопка не нажата
    End If
End Sub
' Функция для получения состояния кнопки
Sub GetSheet1Visibility_Материалы(control As IRibbonControl, ByRef returnedVal)
    ' Проверяем, отображается ли лист "Лист1"
    If SheetExists("Материалы") Then
        returnedVal = Not Sheets("Материалы").visible = xlSheetHidden
    Else
        returnedVal = False ' Если листа нет, кнопка не нажата
    End If
End Sub
' Функция для получения состояния кнопки
Sub GetSheet1Visibility_Исп_схемы(control As IRibbonControl, ByRef returnedVal)
    ' Проверяем, отображается ли лист "Лист1"
    If SheetExists("Исп.схемы") Then
        returnedVal = Not Sheets("Исп.схемы").visible = xlSheetHidden
    Else
        returnedVal = False ' Если листа нет, кнопка не нажата
    End If
End Sub
' Функция для получения состояния кнопки
Sub GetSheet1Visibility_Протоколы(control As IRibbonControl, ByRef returnedVal)
    ' Проверяем, отображается ли лист "Лист1"
    If SheetExists("Протоколы") Then
        returnedVal = Not Sheets("Протоколы").visible = xlSheetHidden
    Else
        returnedVal = False ' Если листа нет, кнопка не нажата
    End If
End Sub
' Вспомогательная функция для проверки существования листа
Function SheetExists(sheetName As String) As Boolean
    On Error Resume Next
    SheetExists = Not Sheets(sheetName) Is Nothing
    On Error GoTo 0
End Function
' Обработчик события нажатия на кнопку "Открыть VBA"
Sub OpenVBEditor(control As IRibbonControl)
    ' Открываем редактор VBA
    Application.VBE.MainWindow.visible = True
End Sub
'======================================================================================

' Функция для получения времени последнего сохранения
Function GetLastSaveTime() As String
    On Error Resume Next
    ' Получаем время последнего сохранения из свойств документа
    Dim lastSaveTime As String
    lastSaveTime = ThisWorkbook.BuiltinDocumentProperties("Last Save Time")
    
    ' Если свойство недоступно, возвращаем "Неизвестно"
    If Err.Number <> 0 Then
        GetLastSaveTime = "Неизвестно"
    Else
        GetLastSaveTime = Format(lastSaveTime, "dd.mm.yyyy hh:mm:ss")
    End If
    On Error GoTo 0
End Function

' Функция для получения динамического текста группы
Sub GetGroupLabel(control As IRibbonControl, ByRef returnedVal)
    ' Возвращаем время последнего сохранения
    returnedVal = "Последнее сохранение: " & GetLastSaveTime()
End Sub

' Процедура для обновления интерфейса
Sub UpdateRibbon()
    If Not objRib Is Nothing Then
        objRib.Invalidate ' Принудительно обновить интерфейс
    End If
End Sub
'======================================================================================
