Attribute VB_Name = "modImport"
Option Explicit

Sub ќчиститьƒанные»з“аблицыјкты()
    Dim ws          As Worksheet
    Dim tbl         As ListObject
    Dim rng         As Range

    ' ѕредполагаетс€, что таблица находитс€ на активном листе
    ''Set ws = ActiveSheet
    Set ws = ThisWorkbook.Sheets("Ѕаза актов")

    ws.Unprotect

    ' »щем таблицу по имени "т_Ѕаза_актов"

    Set tbl = ws.ListObjects("т_Ѕаза_актов")
    On Error GoTo 0

    ' ≈сли таблица найдена, очищаем еЄ содержимое
    'On Error Resume Next
    If Not tbl.DataBodyRange Is Nothing Then
        tbl.DataBodyRange.Delete
        нова€_база_актов
    Else
        нова€_база_актов
        'MsgBox "“аблица с именем 'т_Ѕаза_актов' не найдена на активном листе.", vbExclamation
    End If
End Sub

Sub ќчиститьƒанные»з“аблицыћатериалы()
    Dim ws          As Worksheet
    Dim tbl         As ListObject
    Dim rng         As Range

    Set ws = ThisWorkbook.Sheets("ћатериалы")
    ws.Unprotect

    ' »щем таблицу по имени "т_Ѕаза_актов"
    On Error Resume Next
    Set tbl = ws.ListObjects("т_ћатериалы")
    On Error GoTo 0

    ' ≈сли таблица найдена, очищаем еЄ содержимое
    If Not tbl.DataBodyRange Is Nothing Then
        tbl.DataBodyRange.Delete
        нова€_база_материалов
    Else
        нова€_база_материалов
        'MsgBox "“аблица с именем 'т_ћатериалы' не найдена на активном листе.", vbExclamation
    End If
End Sub

Sub ќчиститьƒанные»з“аблицы—хемы()
    Dim ws          As Worksheet
    Dim tbl         As ListObject
    Dim rng         As Range

    Set ws = Ћист7
    ws.Unprotect

    ' »щем таблицу по имени "т_—хемы"
    On Error Resume Next
    Set tbl = ws.ListObjects("т_—хемы")
    On Error GoTo 0

    ' ≈сли таблица найдена, очищаем еЄ содержимое
    If Not tbl.DataBodyRange Is Nothing Then
        tbl.DataBodyRange.Delete
        нова€_база_схем
    Else
        нова€_база_схем
        'MsgBox "“аблица с именем 'т_ћатериалы' не найдена на активном листе.", vbExclamation
    End If
End Sub

Sub ќчиститьƒанные»з“аблицыѕротоколы()
    Dim ws          As Worksheet
    Dim tbl         As ListObject
    Dim rng         As Range

    Set ws = Ћист9
    ws.Unprotect

    ' »щем таблицу по имени "т_ѕротоколы"
    On Error Resume Next
    Set tbl = ws.ListObjects("т_ѕротоколы")
    On Error GoTo 0

    ' ≈сли таблица найдена, очищаем еЄ содержимое
    If Not tbl.DataBodyRange Is Nothing Then
        tbl.DataBodyRange.Delete
        нова€_база_протоколов
    Else
        нова€_база_протоколов
        'MsgBox "“аблица с именем 'т_ѕротоколы' не найдена на активном листе.", vbExclamation
    End If
End Sub

Sub кнопкаќчиститьјкты()
    If MsgBox("“аблица актов будет очищена. ѕродолжить?", vbYesNo + vbQuestion, "ќчистка таблица актов") = vbYes Then
        ќчиститьƒанные»з“аблицыјкты
    End If
End Sub

Sub кнопкаќчиститьћатериалы()
    If MsgBox("“аблица материалов будет очищена. ѕродолжить?", vbYesNo + vbQuestion, "ќчистка таблица материалов") = vbYes Then
        ќчиститьƒанные»з“аблицыћатериалы
    End If
End Sub
Sub кнопкаќчистить—хемы()
    If MsgBox("“аблица исполнительных схем будет очищена. ѕродолжить?", vbYesNo + vbQuestion, "ќчистка таблица исполнительных схем") = vbYes Then
        ќчиститьƒанные»з“аблицы—хемы
    End If
    ''    Application.ScreenUpdating = False
    ''    If MsgBox("“аблица исполнительных схем будет очищена. ѕродолжить?", vbYesNo + vbQuestion, "ќчистка таблица исполнительных схем") = vbYes Then
    ''        ќчиститьƒанные»менованногоƒиапазона 2, "т_—хемы", ""
    ''
    ''        ''        If »мпортƒанные»менованногоƒиапазона(2, "т_—хемы", "") = 1 Then
    ''        ''          MsgBox "»мпорт завершен"
    ''        ''        Else
    ''        ''          MsgBox "Ќичего не импортировано"
    ''        ''        End If
    ''    End If
    ''    Application.ScreenUpdating = True
End Sub
Sub кнопкаќчиститьѕротоколы()
    If MsgBox("“аблица протоколов будет очищена. ѕродолжить?", vbYesNo + vbQuestion, "ќчистка таблицы протоколов") = vbYes Then
        ќчиститьƒанные»з“аблицыѕротоколы
    End If
End Sub

'-------------------------------------
Sub кнопкаќчистить¬сЄ()
    Application.ScreenUpdating = False
    If MsgBox("¬се данные будут очищены. ѕродолжить?", vbYesNo + vbQuestion, "ќчистка всех данных") = vbYes Then
        ќчиститьƒанные»з“аблицыјкты
        ќчиститьƒанные»з“аблицыћатериалы
        ќчиститьƒанные»з“аблицы—хемы
        ќчиститьƒанные»з“аблицыѕротоколы
        'ќчиститьƒанные»менованногоƒиапазона 2, "т_ћатериалы", ""
        'ќчиститьƒанные»менованногоƒиапазона 2, "т_—хемы", ""
        'ќчиститьƒанные»менованногоƒиапазона 2, "т_ѕротоколы", ""

        MsgBox "ƒанные очищены!"
    End If
    Sheets("Ќастройки").Select
    Application.ScreenUpdating = True
End Sub
'-------------------------------------
Sub кнопка»мпортировать¬сЄ()
    Application.ScreenUpdating = False
    Application.DecimalSeparator = ","
    Application.ThousandsSeparator = " "
    Application.UseSystemSeparators = False
    If MsgBox("¬се существующие данные будут заменены. ѕродолжить?", vbYesNo + vbQuestion, "ќчистка всех данных") = vbYes Then
        'ќчиститьƒанные»менованногоƒиапазона 0, "", ""
        If »мпортƒанные»менованногоƒиапазона(0, "", "") = 1 Then
            ¬осстановить‘ормулы
            MsgBox "»мпорт завершен"
        Else
            MsgBox "Ќичего не импортировано"
        End If
    End If
    Sheets("Ќастройки").Select
    Application.UseSystemSeparators = True
    Application.ScreenUpdating = True
End Sub

'--процедура очистки данных
Public Sub ќчиститьƒанные»менованногоƒиапазона( _
        „тоќчистить As Integer, _
        »менованныйƒиапазон As String, _
        »м€Ћиста As String _
        )
    ''  „тоќчистить         - 0 - все чистим на листах (–еквизиты, Ћюди, Ќастройки, јкты, Ќ“ƒ, ћатериалы, »сп.схемы, ѕротоколы, –еестр »ƒ)
    ''                        1 - все именованные диапазоны на конкретном листе
    ''                        2 - только именованный диапазон
    ''  »менованныйƒиапазон - название именованного диапазона, если необходимо
    ''  »м€Ћиста            - название листа, если необходимо

    Dim _
            range_del     As Range, _
            sheet_name    As Variant, _
            i             As Integer, _
            sheets_r_name As Dictionary, _
            temp_str      As String, _
            is_protect    As Integer


    Set sheets_r_name = ќпределить»менаЋистовƒиапазонов

    'проверим, что параметры заданы корректно
    If „тоќчистить = 2 Then
        If »менованныйƒиапазон = "" Then
            MsgBox "Ќе указан именованный диапазон"
            Exit Sub
        End If
    ElseIf „тоќчистить = 1 Then
        If »м€Ћиста = "" Then
            MsgBox "Ќе указано им€ листа"
            Exit Sub
        End If
    End If
    '--
    If „тоќчистить = 2 Then   'очищаем конкретный объект
        On Error Resume Next
        Set range_del = ThisWorkbook.Application.Range(»менованныйƒиапазон)

        If Err.Number <> 0 Then    'очищаемого объекта нет
            On Error GoTo 0
            MsgBox "»менованного диапазона " & »менованныйƒиапазон & " нет"
            Exit Sub
        End If
        On Error GoTo 0

        '--проверим защищен ли лист
        temp_str = range_del.Worksheet.Name
        If Worksheets(temp_str).ProtectContents Then
            is_protect = 1
            Worksheets(temp_str).Unprotect
        Else
            is_protect = 0
        End If
        '--

        If range_del.Rows.Count > 1 Then
            range_del.Delete  'если несколько строк, то удал€ем
        Else
            range_del.ClearContents    'если одна строка или €чейка, то чистим
        End If

        'вернем защиту листа
        If is_protect = 1 Then
            If temp_str = "Ѕаза актов" Then
                Call protect_Acts
            ElseIf temp_str = "ћатериалы" Then
                Call protect_Materials
            Else
                MsgBox "«ащита листа " & temp_str & " не установлена."
            End If
        End If

    ElseIf „тоќчистить = 1 Then   'очищаем конкретный лист
        'в словаре листов берем нужный и далее цикл по коллекции именованых €чеек/сводных таблиц
        If sheets_r_name.Exists(»м€Ћиста) Then
            '--проверим защищен ли лист
            If Worksheets(»м€Ћиста).ProtectContents Then
                is_protect = 1
                Worksheets(»м€Ћиста).Unprotect
            Else
                is_protect = 0
            End If
            '--

            For i = 1 To sheets_r_name.Item(»м€Ћиста).Count
                temp_str = sheets_r_name.Item(»м€Ћиста)(i)
                ќчиститьƒанные»менованногоƒиапазона 2, temp_str, ""    'очистить конкретный именованный диапазон
            Next i
            'вернем защиту листа
            If is_protect = 1 Then
                If »м€Ћиста = "Ѕаза актов" Then
                    Call protect_Acts
                ElseIf »м€Ћиста = "ћатериалы" Then
                    Call protect_Materials
                Else
                    MsgBox "«ащита листа " & »м€Ћиста & " не установлена."
                End If
            End If

        Else
            MsgBox "Ќет листа " & »м€Ћиста
            Exit Sub
        End If

    ElseIf „тоќчистить = 0 Then   'очищаем все
        'в словаре смотрим все листы и дл€ каждого запускаем процедуру очистки
        For Each sheet_name In sheets_r_name.keys
            temp_str = sheet_name
            ќчиститьƒанные»менованногоƒиапазона 1, "", temp_str
        Next
    End If

    '  примеры вызовов
    '  ќчиститьƒанные»менованногоƒиапазона 0, "", ""
    '  ќчиститьƒанные»менованногоƒиапазона 1, "", "–еквизиты"
    '  ќчиститьƒанные»менованногоƒиапазона 2, "название_объекта", ""

End Sub

''--перечень листов и диапазонов, которые чистим и импортируем
''--¬ключил библиотеку "Microsoft Scripting Runtime", чтобы работать со словарем (Dictionary)
''--листы храним в словаре, именованные диапазоны в коллекци€х
Public Function ќпределить»менаЋистовƒиапазонов() As Dictionary
    Dim _
            range_coll As Collection, _
            sheets_name As String, _
            range_name

    Set ќпределить»менаЋистовƒиапазонов = New Dictionary
    '--первый лист
    sheets_name = "–еквизиты"
    Set range_coll = New Collection
    For Each range_name In Array("адрес_объекта", _
            "название_объекта", "наименование_генподр€дчика", "наименование_заказчика", "наименование_подр€дчика", _
            "наименование_проектировщика", "реквизиты_генподр€дчика", "реквизиты_заказчика", "реквизиты_подр€дчика", _
            "реквизиты_проектировщика", "название_объекта_ј¬ ", "ј¬ _код_строительства", "ј¬ _√ѕ_должность", _
            "‘»ќ_√ѕ_ј¬ ", "ј¬ _— _должность", "‘»ќ_— _ј¬ ", "ј¬ _«ак_должность", "‘»ќ_«ак_ј¬ ", "ј¬ _должность_иной1", "‘»ќ_»н1_ј¬ ")
        range_coll.Add range_name     '--добавим наименование в коллекцию
    Next
    Set ќпределить»менаЋистовƒиапазонов.Item(sheets_name) = range_coll  '--добавим коллекцию в словарь

    '--второй лист
    sheets_name = "Ћюди"
    Set range_coll = New Collection
    For Each range_name In Array("т_Ћюди")
        range_coll.Add range_name
    Next
    Set ќпределить»менаЋистовƒиапазонов.Item(sheets_name) = range_coll

    '--третий
    sheets_name = "Ќастройки"
    Set range_coll = New Collection
    For Each range_name In Array("Ќј—“–_ј¬ _в_јќ—–", "јќќ _перечислитьћатериалы", "‘»ќ_подписантов", "—оздать–еестрћатјќ—–", _
            "—оздать–еестрѕрилјќ—–", "—оздать–еестр—хемјќќ _јќ—–", "Ќј—“–_названи€_мат_прил", "Ќј—“–_—оздать_ѕƒ‘", _
            "Ќј—“–_удал_јЌ", "Ќј—“–_удал_»ное", "Ќј—“–_удал_ѕодр", _
            "мс1", "мс2", "мс3", "мс4", "мс5", "мс6", "мс7", "мс8", "мс9", _
            "мс10", "мс11", "мс12", "мс13")
        '”брал "qћаска", вместо добавил мс1 - мс13
        range_coll.Add range_name
    Next
    Set ќпределить»менаЋистовƒиапазонов.Item(sheets_name) = range_coll

    '--
    sheets_name = "Ѕаза актов"
    Set range_coll = New Collection
    For Each range_name In Array("т_Ѕаза_актов")
        range_coll.Add range_name
    Next
    Set ќпределить»менаЋистовƒиапазонов.Item(sheets_name) = range_coll

    '--
    sheets_name = "Ќ“ƒ"
    Set range_coll = New Collection
    For Each range_name In Array("Ѕаза_Ќ“ƒ")
        range_coll.Add range_name
    Next
    Set ќпределить»менаЋистовƒиапазонов.Item(sheets_name) = range_coll

    '--
    sheets_name = "ћатериалы"
    Set range_coll = New Collection
    For Each range_name In Array("т_ћатериалы")
        range_coll.Add range_name
    Next
    Set ќпределить»менаЋистовƒиапазонов.Item(sheets_name) = range_coll

    '--
    sheets_name = "»сп.схемы"
    Set range_coll = New Collection
    For Each range_name In Array("т_—хемы")
        range_coll.Add range_name
    Next
    Set ќпределить»менаЋистовƒиапазонов.Item(sheets_name) = range_coll

    '--
    sheets_name = "ѕротоколы"
    Set range_coll = New Collection
    For Each range_name In Array("т_ѕротоколы")
        range_coll.Add range_name
    Next
    Set ќпределить»менаЋистовƒиапазонов.Item(sheets_name) = range_coll

    '--
    sheets_name = "–еестр »ƒ"
    Set range_coll = New Collection
    For Each range_name In Array("т»ƒ", "тЌомер»ƒ")
        range_coll.Add range_name
    Next
    Set ќпределить»менаЋистовƒиапазонов.Item(sheets_name) = range_coll

End Function
Function »мпортƒанные»менованногоƒиапазона( _
        „тоѕереносить As Integer, _
        »менованныйƒиапазон As String, _
        »м€Ћиста As String _
        ) As Integer
    ''  „тоѕереносить       - 0 - все переносим на листах (–еквизиты, Ћюди, Ќастройки, јкты, Ќ“ƒ, ћатериалы, »сп.схемы, ѕротоколы, –еестр »ƒ)
    ''                        1 - все именованные диапазоны на конкретном листе
    ''                        2 - только именованный диапазон
    ''  »менованныйƒиапазон - название именованного диапазона, если необходимо
    ''  »м€Ћиста            - название листа, если необходимо
    ''  »м€‘айла            - название файла с импортируемыми данными
        Application.DecimalSeparator = ","
        Application.ThousandsSeparator = " "
        Application.UseSystemSeparators = False
    Dim _
            range_name        As Range, _
            sheet_name        As Variant, _
            i                 As Integer, _
            sheets_r_name     As Dictionary, _
            temp_str          As String, _
            imp_book          As Workbook, _
            tek_book          As Workbook, _
            imp_sheet         As Worksheet, _
            tek_sheet         As Worksheet, _
            diap_name         As String, _
            imp_list_o_name   As ListObject, _
            tek_list_o_name   As ListObject, _
            is_list_o         As Integer, _
            is_exist_o        As Integer, _
            num_field         As Integer, _
            imp_num_field     As Integer, _
            err_struct        As Integer, _
            list_o_d, _
            r1                As String, _
            r2                As String, _
            »м€‘айла          As String, _
            is_protect        As Integer, _
            versionDate       As Variant, _
            needsRename       As Boolean

    »м€‘айла = Application.GetOpenFilename("Excel files(*.xlsm),*.xlsm", 1, "¬ыбор файла", , False)

    If »м€‘айла = "False" Then
        MsgBox "Ќе выбран файл"
        Exit Function
    End If
    
    ќчиститьƒанные»менованногоƒиапазона 0, "", ""

    »мпортƒанные»менованногоƒиапазона = 0
    Set sheets_r_name = ќпределить»менаЋистовƒиапазонов

    'проверим, что параметры заданы корректно
    If „тоѕереносить = 2 Then
        If »менованныйƒиапазон = "" Then
            MsgBox "Ќе указан именованный диапазон"
            Exit Function
        End If
    ElseIf „тоѕереносить = 1 Then
        If »м€Ћиста = "" Then
            MsgBox "Ќе указано им€ листа"
            Exit Function
        End If
    End If
    If »м€‘айла = "" Then
        MsgBox "”кажите им€ файла"
        Exit Function
    End If
    '--

    Set tek_book = ActiveWorkbook                   'текуща€ книга
    Set imp_book = Workbooks.Open(»м€‘айла, , True)    'откроем книгу из которой берем данные
    
    ' ѕроверка версии файла
    needsRename = False
    On Error Resume Next
    Set imp_sheet = imp_book.Sheets("—правочники")
    If Not imp_sheet Is Nothing Then
        versionDate = imp_sheet.Range("B2").value
        If IsDate(versionDate) Then
            If CDate(versionDate) < CDate("01.04.2025") Then
                needsRename = True
            End If
        Else
            needsRename = True
        End If
    Else
        needsRename = True
    End If
    On Error GoTo 0
    
    ' ѕереименование листов и таблиц при необходимости
    If needsRename Then
        On Error Resume Next
        ' ѕереименование листов
        For Each imp_sheet In imp_book.Sheets
            Select Case imp_sheet.Name
                Case "јкты"
                    imp_sheet.Name = "Ѕаза актов"
                Case "»сп. схемы"
                    imp_sheet.Name = "»сп.схемы"
                Case "—ѕ"
                    imp_sheet.Name = "Ќ“ƒ"
                Case "»ƒ"
                    imp_sheet.Name = "–еестр »ƒ"
            End Select
        Next imp_sheet
        
        ' ѕереименование таблиц
        For Each imp_sheet In imp_book.Sheets
            For Each imp_list_o_name In imp_sheet.ListObjects
                Select Case imp_list_o_name.Name
                    Case "Ѕаза_—ѕ"
                        imp_list_o_name.Name = "Ѕаза_Ќ“ƒ"
                    ' ћожно добавить другие переименовани€ таблиц при необходимости
                End Select
            Next imp_list_o_name
        Next imp_sheet
        On Error GoTo 0
    End If

    'цикл по словарю и коллекци€м
    For Each sheet_name In sheets_r_name.keys             'перебираем листы
        If sheets_r_name.Exists(sheet_name) Then          'лист существует
            For i = 1 To sheets_r_name.Item(sheet_name).Count    'перебираем имен.диапазоны
                diap_name = sheets_r_name.Item(sheet_name)(i)
                'смотрим, что необходимо обновить
                If _
                        („тоѕереносить = 2 And diap_name = »менованныйƒиапазон) Or _
                        („тоѕереносить = 1 And sheet_name = »м€Ћиста) Or _
                        („тоѕереносить = 0) _
                        Then

                    'текуща€ книга  проверим есть ли объект и €л€етс€ ли он таблицей
                    is_exist_o = 0    'объект есть
                    is_list_o = 0    'одна €чейка
                    On Error Resume Next
                    Set tek_sheet = tek_book.Sheets(sheet_name)
                    On Error GoTo 0
                    If tek_sheet Is Nothing Then
                        is_exist_o = 1    'нет
                    End If
                    On Error Resume Next
                    Set range_name = tek_sheet.Range(diap_name)
                    On Error GoTo 0
                    If range_name Is Nothing Then
                        is_exist_o = 1    'нет
                    End If
                    On Error Resume Next
                    Set tek_list_o_name = tek_sheet.ListObjects(diap_name)
                    On Error GoTo 0
                    If Not tek_list_o_name Is Nothing Then
                        is_list_o = 1    'диапазон €вл€етс€ таблицей
                    End If
                    Set range_name = Nothing

                    'импорт книга  проверим есть ли объект и €л€етс€ ли он таблицей
                    On Error Resume Next
                    Set imp_sheet = imp_book.Sheets(sheet_name)
                    On Error GoTo 0
                    If imp_sheet Is Nothing Then
                        is_exist_o = 1    'нет
                    End If
                    On Error Resume Next
                    Set range_name = imp_sheet.Range(diap_name)
                    On Error GoTo 0
                    If range_name Is Nothing Then
                        is_exist_o = 1    'нет
                    End If
                    On Error Resume Next
                    Set imp_list_o_name = imp_sheet.ListObjects(diap_name)
                    On Error GoTo 0
                    If Not imp_list_o_name Is Nothing Then
                        is_list_o = 1    'диапазон €вл€етс€ таблицей
                    End If
                    Set range_name = Nothing

                    '--проверим защищен ли лист
                    If tek_sheet.ProtectContents Then
                        is_protect = 1
                        tek_sheet.Unprotect
                    Else
                        is_protect = 0
                    End If
                    '--

                    If is_exist_o = 0 Then
                        If is_list_o = 0 Then
                            tek_sheet.Range(diap_name) = imp_sheet.Range(diap_name)
                            »мпортƒанные»менованногоƒиапазона = 1
                        Else
                            'проверим наименование столбцов
                            err_struct = 0
                            For num_field = 1 To tek_list_o_name.ListColumns.Count
                                If tek_list_o_name.HeaderRowRange(num_field) <> imp_list_o_name.HeaderRowRange(num_field) Then
                                    err_struct = 1
                                    Exit For
                                End If
                            Next num_field
                            'мен€ем размер таблицы из расчета, что она пуста и в ней только 1 строка + заголовок
                            On Error GoTo err_imp
                            temp_str = tek_list_o_name.ListColumns(1).Range.Address
                            r1 = Mid(temp_str, 1, InStr(temp_str, ":") - 1)
                            temp_str = tek_list_o_name.ListColumns(tek_list_o_name.ListColumns.Count).Range.Address
                            r2 = Mid(temp_str, InStr(temp_str, ":") + 1, Len(temp_str))
                            r2 = Mid(r2, 1, InStrRev(r2, "$")) & Mid(r2, InStrRev(r2, "$") + 1, Len(r2)) + imp_list_o_name.ListRows.Count - 1

                            'исключение дл€ таблицы т_ѕор€докѕојктам, добавим строки, чтобы в дальнейшем не залазить на таблицу т_Ўаблоныјктов
                            If diap_name = "т_ѕор€докѕојктам" Then
                                num_field = tek_list_o_name.ListColumns(1).Range.row + 1
                                Do While tek_sheet.Cells(num_field, tek_list_o_name.ListColumns(1).Range.column).value = ""
                                    If num_field = tek_list_o_name.ListColumns(1).Range.row + imp_list_o_name.ListRows.Count + 3 Then
                                        Exit Do
                                    End If
                                    num_field = num_field + 1
                                Loop
                                tek_sheet.Rows(num_field - 1 & ":" & num_field + imp_list_o_name.ListRows.Count - 3).Insert Shift:=xlDown, CopyOrigin:=xlFormatFromLeftOrAbove
                            End If
                            '

                            tek_list_o_name.Resize Range(r1 & ":" & r2)
                            On Error GoTo 0

                            'если в таблице одна строка, то необходимо вызвать процедуру вставки строки, чтобы в дальнейшем вставка всей таблицы происходила без ошибок
                            If Not tek_list_o_name.InsertRowRange Is Nothing Then
                                tek_list_o_name.InsertRowRange.Insert
                            End If
                            '

                            If err_struct = 0 Then
                                'структура табл совпадает
                                list_o_d = imp_list_o_name.DataBodyRange
                                tek_list_o_name.DataBodyRange = list_o_d
                            Else
                                'структура табл разна€ вставл€ем данные по столбикам
                                For num_field = 1 To tek_list_o_name.ListColumns.Count
                                    For imp_num_field = 1 To imp_list_o_name.ListColumns.Count
                                        If tek_list_o_name.HeaderRowRange(num_field) = imp_list_o_name.HeaderRowRange(imp_num_field) Then
                                            tek_sheet.Range(tek_list_o_name.ListColumns(num_field).Range.Address) = imp_sheet.Range(imp_list_o_name.ListColumns(imp_num_field).Range.Address).value
                                            Exit For
                                        End If
                                    Next
                                Next

                            End If

                            »мпортƒанные»менованногоƒиапазона = 1
                        End If
                    End If

'                    'вернем защиту листа
'                    If is_protect = 1 Then
'                        If sheet_name = "Ѕаза актов" Then
'                            Call protect_Acts
'                        ElseIf sheet_name = "ћатериалы" Then
'                            Call protect_Materials
'                        Else
'                            MsgBox "«ащита листа " & sheet_name & " не установлена."
'                        End If
'                    End If

                    Set tek_sheet = Nothing
                    Set imp_sheet = Nothing
                    Set tek_list_o_name = Nothing
                    Set imp_list_o_name = Nothing
                End If
            Next i
        End If
    Next

ex_f:
    imp_book.Close False
    Exit Function

err_imp:
    On Error GoTo 0
    MsgBox "ѕри импорте данных возникла ошибка"
    GoTo ex_f
    Application.UseSystemSeparators = True
End Function

Sub ¬осстановить‘ормулы()
    Dim ws          As Worksheet
    Dim tbl         As ListObject
    Dim formulaCol  As ListColumn
    Dim formula     As String

    Ћист3.Unprotect

    ' ”становить рабочий лист (замените "Ћист1" на им€ вашего листа)
    Set ws = ThisWorkbook.Worksheets("Ѕаза актов")

    ' ”становить таблицу
    Set tbl = ws.ListObjects("т_Ѕаза_актов")

    ' ”становить столбец "–абота"
    Set formulaCol = tbl.ListColumns("»тоговый номер акта")

    ' —оставить формулу
    'formula = "=IF(ISBLANK(мс2),"""",INDIRECT(""т_Ѕаза_актов[@""&мс2&""]""))"
    formula = "=мс1&@IF(ISBLANK(мс2),"""",INDIRECT(""т_Ѕаза_актов[@""&мс2&""]""))&" & _
            "мс3&@IF(ISBLANK(мс4),"""",INDIRECT(""т_Ѕаза_актов[@""&мс4&""]""))&" & _
            "мс5&@IF(ISBLANK(мс6),"""",INDIRECT(""т_Ѕаза_актов[@""&мс6&""]""))&" & _
            "мс7&@IF(ISBLANK(мс8),"""",INDIRECT(""т_Ѕаза_актов[@""&мс8&""]""))&" & _
            "мс9&@IF(ISBLANK(мс10),"""",INDIRECT(""т_Ѕаза_актов[@""&мс10&""]""))&" & _
            "мс11&@IF(ISBLANK(мс12),"""",INDIRECT(""т_Ѕаза_актов[@""&мс12&""]""))&мс13"

    ' ¬ставить формулу в столбец "»тоговый номер акта"
    formulaCol.DataBodyRange.formula = formula

    Set formulaCol = tbl.ListColumns("јвтоназвание работ")

    formula = "=TRIM([@[Ќаименование работ]]&"" ""&[@”ровень1]&"" ""&[@”ровень2]&"" ""&[@”ровень3]&"" ""&[@[ќтм.]]&"" ""&[@[¬ ос€х]]&"" ""&" & _
            "IF(ISBLANK([@ќбъЄм]),"""","" (""&[@ќбъЄм]&"" ""&[@[≈д.изм.]]&"")""" & _
            "))"
    formulaCol.DataBodyRange.formula = formula
    protect_Acts
End Sub





