Attribute VB_Name = "CURSOR_отображение"
Sub Отображение_Доп_Акты(control As IRibbonControl, isPressed As Boolean)
Application.ScreenUpdating = False
    Dim wsSettings As Worksheet
    Dim wsList As Worksheet
    Dim tbl As ListObject
    Dim lastRow As Long
    Dim i As Long
    Dim sheetName As String

    ' Получаем ссылку на лист "Настройки"
    On Error Resume Next
    Set wsSettings = ThisWorkbook.Sheets("Настройки")
    On Error GoTo 0

    ' Проверяем, существует ли лист "Настройки"
    If wsSettings Is Nothing Then
        MsgBox "Лист 'Настройки' не найден!", vbExclamation
        Exit Sub
    End If

    ' Получаем ссылку на таблицу "т_ШаблоныАктов"
    On Error Resume Next
    Set tbl = wsSettings.ListObjects("т_ШаблоныАктов")
    On Error GoTo 0

    ' Проверяем, существует ли таблица "т_ШаблоныАктов"
    If tbl Is Nothing Then
        MsgBox "Таблица 'т_ШаблоныАктов' не найдена на листе 'Настройки'!", vbExclamation
        Exit Sub
    End If

    ' Проходим по всем строкам таблицы
    For i = 1 To tbl.ListRows.Count
        sheetName = tbl.ListColumns("Шифр").DataBodyRange(i).value ' Значение в столбце "Шифр"

        ' Пропускаем пустые ячейки
        If Trim(sheetName) <> "" Then
            ' Проверяем, существует ли лист с таким именем
            On Error Resume Next
            Set wsList = ThisWorkbook.Sheets(sheetName)
            On Error GoTo 0

            If Not wsList Is Nothing Then
                ' Если лист найден, управляем его видимостью
                If isPressed Then
                    wsList.visible = xlSheetVisible ' Показываем лист
                Else
                    wsList.visible = xlSheetHidden ' Скрываем лист
                End If
            Else
                ' Если лист не найден, выводим предупреждение (опционально)
                Debug.Print "Лист '" & sheetName & "' не найден!"
            End If

            ' Очищаем ссылку на лист для следующей итерации
            Set wsList = Nothing
        End If
    Next i

    ' Переходим на первый лист или другой указанный лист при необходимости
    If isPressed Then
        ' Активируем первый найденный лист из списка
        On Error Resume Next
        sheetName = tbl.ListColumns("Шифр").DataBodyRange(1).value
        Set wsList = ThisWorkbook.Sheets(sheetName)
        If Not wsList Is Nothing Then wsList.Activate
        On Error GoTo 0
    Else
        ' Переходим на лист "Настройки"
        wsSettings.Activate
    End If
Application.ScreenUpdating = True
End Sub
Sub Отображение_ЖВК(control As IRibbonControl, isPressed As Boolean)
Application.ScreenUpdating = False
    Dim wsSettings As Worksheet
    Dim wsSettings2 As Worksheet
    Dim wsActs As Worksheet

    ' Получаем ссылки на нужные листы
    On Error Resume Next
    Set wsSettings = ThisWorkbook.Sheets("ЖВЗП")
    Set wsSettings2 = ThisWorkbook.Sheets("ЖВК")
    Set wsActs = ThisWorkbook.Sheets("База актов")
    On Error GoTo 0

    ' Проверяем, существуют ли указанные листы
    If wsSettings Is Nothing Then
        MsgBox "Лист 'ЖВЗП' не найден!", vbExclamation
        Exit Sub
    End If

    If wsSettings2 Is Nothing Then
        MsgBox "Лист 'ЖВК' не найден!", vbExclamation
        Exit Sub
    End If

    If wsActs Is Nothing Then
        MsgBox "Лист 'База актов' не найден!", vbExclamation
        Exit Sub
    End If

    ' Логика переключения
    If isPressed Then
        ' Если кнопка включена, показываем листы "ЖВК" и "ЖВЗП"
        wsSettings.visible = xlSheetVisible
        wsSettings2.visible = xlSheetVisible
        wsSettings.Activate
    Else
        ' Если кнопка выключена, скрываем листы "ЖВК" и "ЖВЗП", переходим на "База актов"
        wsSettings.visible = xlSheetHidden
        wsSettings2.visible = xlSheetHidden
        wsActs.Activate
    End If
Application.ScreenUpdating = True
End Sub

Sub Отображение_Настройки(control As IRibbonControl, isPressed As Boolean)
Application.ScreenUpdating = False
    Dim wsSettings As Worksheet
    Dim wsActs As Worksheet

    ' Получаем ссылки на нужные листы
    On Error Resume Next
    Set wsSettings = ThisWorkbook.Sheets("Настройки")
    Set wsActs = ThisWorkbook.Sheets("База актов")
    On Error GoTo 0

    ' Проверяем, существуют ли указанные листы
    If wsSettings Is Nothing Then
        MsgBox "Лист 'Настройки' не найден!", vbExclamation
        Exit Sub
    End If

    If wsActs Is Nothing Then
        MsgBox "Лист 'База актов' не найден!", vbExclamation
        Exit Sub
    End If

    ' Логика переключения
    If isPressed Then
        ' Если кнопка включена, показываем лист "Настройки"
        wsSettings.visible = xlSheetVisible
        wsSettings.Activate
    Else
        ' Если кнопка выключена, скрываем лист "Настройки" и переходим на "База актов"
        wsSettings.visible = xlSheetHidden
        wsActs.Activate
    End If
Application.ScreenUpdating = True
End Sub
Sub Отображение_НТД(control As IRibbonControl, isPressed As Boolean)
Application.ScreenUpdating = False
    Dim wsSettings As Worksheet
    Dim wsActs As Worksheet

    ' Получаем ссылки на нужные листы
    On Error Resume Next
    Set wsSettings = ThisWorkbook.Sheets("НТД")
    Set wsActs = ThisWorkbook.Sheets("База актов")
    On Error GoTo 0

    ' Проверяем, существуют ли указанные листы
    If wsSettings Is Nothing Then
        MsgBox "Лист 'НТД' не найден!", vbExclamation
        Exit Sub
    End If

    If wsActs Is Nothing Then
        MsgBox "Лист 'База актов' не найден!", vbExclamation
        Exit Sub
    End If

    ' Логика переключения
    If isPressed Then
        ' Если кнопка включена, показываем лист "НТД"
        wsSettings.visible = xlSheetVisible
        wsSettings.Activate
    Else
        ' Если кнопка выключена, скрываем лист "НТД" и переходим на "База актов"
        wsSettings.visible = xlSheetHidden
        wsActs.Activate
    End If
Application.ScreenUpdating = True
End Sub
Sub Отображение_Люди(control As IRibbonControl, isPressed As Boolean)
Application.ScreenUpdating = False
    Dim wsSettings As Worksheet
    Dim wsActs As Worksheet

    ' Получаем ссылки на нужные листы
    On Error Resume Next
    Set wsSettings = ThisWorkbook.Sheets("Люди")
    Set wsActs = ThisWorkbook.Sheets("База актов")
    On Error GoTo 0

    ' Проверяем, существуют ли указанные листы
    If wsSettings Is Nothing Then
        MsgBox "Лист 'Люди' не найден!", vbExclamation
        Exit Sub
    End If

    If wsActs Is Nothing Then
        MsgBox "Лист 'База актов' не найден!", vbExclamation
        Exit Sub
    End If

    ' Логика переключения
    If isPressed Then
        ' Если кнопка включена, показываем лист "Люди"
        wsSettings.visible = xlSheetVisible
        wsSettings.Activate
    Else
        ' Если кнопка выключена, скрываем лист "Люди" и переходим на "База актов"
        wsSettings.visible = xlSheetHidden
        wsActs.Activate
    End If
Application.ScreenUpdating = True
End Sub
Sub Отображение_Реквизиты(control As IRibbonControl, isPressed As Boolean)
Application.ScreenUpdating = False
    Dim wsSettings As Worksheet
    Dim wsActs As Worksheet

    ' Получаем ссылки на нужные листы
    On Error Resume Next
    Set wsSettings = ThisWorkbook.Sheets("Реквизиты")
    Set wsActs = ThisWorkbook.Sheets("База актов")
    On Error GoTo 0

    ' Проверяем, существуют ли указанные листы
    If wsSettings Is Nothing Then
        MsgBox "Лист 'Реквизиты' не найден!", vbExclamation
        Exit Sub
    End If

    If wsActs Is Nothing Then
        MsgBox "Лист 'База актов' не найден!", vbExclamation
        Exit Sub
    End If

    ' Логика переключения
    If isPressed Then
        ' Если кнопка включена, показываем лист "Реквизиты"
        wsSettings.visible = xlSheetVisible
        wsSettings.Activate
    Else
        ' Если кнопка выключена, скрываем лист "Реквизиты" и переходим на "База актов"
        wsSettings.visible = xlSheetHidden
        wsActs.Activate
    End If
Application.ScreenUpdating = True
End Sub
Sub Отображение_Реестр_ИД(control As IRibbonControl, isPressed As Boolean)
Application.ScreenUpdating = False
    Dim wsSettings As Worksheet
    Dim wsActs As Worksheet

    ' Получаем ссылки на нужные листы
    On Error Resume Next
    Set wsSettings = ThisWorkbook.Sheets("Реестр ИД")
    Set wsActs = ThisWorkbook.Sheets("База актов")
    On Error GoTo 0

    ' Проверяем, существуют ли указанные листы
    If wsSettings Is Nothing Then
        MsgBox "Лист 'Реестр ИД' не найден!", vbExclamation
        Exit Sub
    End If

    If wsActs Is Nothing Then
        MsgBox "Лист 'База актов' не найден!", vbExclamation
        Exit Sub
    End If

    ' Логика переключения
    If isPressed Then
        ' Если кнопка включена, показываем лист "Реквизиты"
        wsSettings.visible = xlSheetVisible
        wsSettings.Activate
    Else
        ' Если кнопка выключена, скрываем лист "Реквизиты" и переходим на "База актов"
        wsSettings.visible = xlSheetHidden
        wsActs.Activate
    End If
Application.ScreenUpdating = True
End Sub
Sub Отображение_Протоколы(control As IRibbonControl, isPressed As Boolean)
Application.ScreenUpdating = False
    Dim wsSettings As Worksheet
    Dim wsActs As Worksheet

    ' Получаем ссылки на нужные листы
    On Error Resume Next
    Set wsSettings = ThisWorkbook.Sheets("Протоколы")
    Set wsActs = ThisWorkbook.Sheets("База актов")
    On Error GoTo 0

    ' Проверяем, существуют ли указанные листы
    If wsSettings Is Nothing Then
        MsgBox "Лист 'Протоколы' не найден!", vbExclamation
        Exit Sub
    End If

    If wsActs Is Nothing Then
        MsgBox "Лист 'База актов' не найден!", vbExclamation
        Exit Sub
    End If

    ' Логика переключения
    If isPressed Then
        ' Если кнопка включена, показываем лист "i"
        wsSettings.visible = xlSheetVisible
        wsSettings.Activate
    Else
        ' Если кнопка выключена, скрываем лист "i" и переходим на "База актов"
        wsSettings.visible = xlSheetHidden
        wsActs.Activate
    End If
Application.ScreenUpdating = True
End Sub
Sub Отображение_Материалы(control As IRibbonControl, isPressed As Boolean)
Application.ScreenUpdating = False
    Dim wsSettings As Worksheet
    Dim wsActs As Worksheet

    ' Получаем ссылки на нужные листы
    On Error Resume Next
    Set wsSettings = ThisWorkbook.Sheets("Материалы")
    Set wsActs = ThisWorkbook.Sheets("База актов")
    On Error GoTo 0

    ' Проверяем, существуют ли указанные листы
    If wsSettings Is Nothing Then
        MsgBox "Лист 'Материалы' не найден!", vbExclamation
        Exit Sub
    End If

    If wsActs Is Nothing Then
        MsgBox "Лист 'База актов' не найден!", vbExclamation
        Exit Sub
    End If

    ' Логика переключения
    If isPressed Then
        ' Если кнопка включена, показываем лист "i"
        wsSettings.visible = xlSheetVisible
        wsSettings.Activate
    Else
        ' Если кнопка выключена, скрываем лист "i" и переходим на "База актов"
        wsSettings.visible = xlSheetHidden
        wsActs.Activate
    End If
Application.ScreenUpdating = True
End Sub
Sub Отображение_Исп_схемы(control As IRibbonControl, isPressed As Boolean)
Application.ScreenUpdating = False
    Dim wsSettings As Worksheet
    Dim wsActs As Worksheet

    ' Получаем ссылки на нужные листы
    On Error Resume Next
    Set wsSettings = ThisWorkbook.Sheets("Исп.схемы")
    Set wsActs = ThisWorkbook.Sheets("База актов")
    On Error GoTo 0

    ' Проверяем, существуют ли указанные листы
    If wsSettings Is Nothing Then
        MsgBox "Лист 'Исп.схемы' не найден!", vbExclamation
        Exit Sub
    End If

    If wsActs Is Nothing Then
        MsgBox "Лист 'База актов' не найден!", vbExclamation
        Exit Sub
    End If

    ' Логика переключения
    If isPressed Then
        ' Если кнопка включена, показываем лист "i"
        wsSettings.visible = xlSheetVisible
        wsSettings.Activate
    Else
        ' Если кнопка выключена, скрываем лист "i" и переходим на "База актов"
        wsSettings.visible = xlSheetHidden
        wsActs.Activate
    End If
Application.ScreenUpdating = True
End Sub
Sub Отображение_i2(control As IRibbonControl, isPressed As Boolean)
Application.ScreenUpdating = False
    Dim wsSettings As Worksheet
    Dim wsActs As Worksheet

    ' Получаем ссылки на нужные листы
    On Error Resume Next
    Set wsSettings = ThisWorkbook.Sheets("i")
    Set wsActs = ThisWorkbook.Sheets("База актов")
    On Error GoTo 0

    ' Проверяем, существуют ли указанные листы
    If wsSettings Is Nothing Then
        MsgBox "Лист 'i' не найден!", vbExclamation
        Exit Sub
    End If

    If wsActs Is Nothing Then
        MsgBox "Лист 'База актов' не найден!", vbExclamation
        Exit Sub
    End If

    ' Логика переключения
    If isPressed Then
        ' Если кнопка включена, показываем лист "i" и скрываем "База актов"
        wsSettings.visible = xlSheetVisible
        wsActs.visible = xlSheetHidden
        wsSettings.Activate
    Else
        ' Если кнопка выключена, показываем лист "База актов" и скрываем "i"
        wsActs.visible = xlSheetVisible
        wsSettings.visible = xlSheetHidden
        wsActs.Activate
    End If
Application.ScreenUpdating = True
End Sub
Sub Отображение_i(control As IRibbonControl, isPressed As Boolean)
Application.ScreenUpdating = False
    Dim wsSettings As Worksheet
    Dim wsActs As Worksheet

    ' Получаем ссылки на нужные листы
    On Error Resume Next
    Set wsSettings = ThisWorkbook.Sheets("i")
    Set wsActs = ThisWorkbook.Sheets("База актов")
    On Error GoTo 0

    ' Проверяем, существуют ли указанные листы
    If wsSettings Is Nothing Then
        MsgBox "Лист 'i' не найден!", vbExclamation
        Exit Sub
    End If

    If wsActs Is Nothing Then
        MsgBox "Лист 'База актов' не найден!", vbExclamation
        Exit Sub
    End If

    ' Логика переключения
    If isPressed Then
        ' Если кнопка включена, показываем лист "i"
        wsSettings.visible = xlSheetVisible
        wsSettings.Activate
    Else
        ' Если кнопка выключена, скрываем лист "i" и переходим на "База актов"
        wsSettings.visible = xlSheetHidden
        wsActs.Activate
    End If
Application.ScreenUpdating = True
End Sub
