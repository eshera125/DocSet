Attribute VB_Name = "modAVK"
Option Explicit

' ===================================================================================================
' Макрос: создать_АВК
' Описание: Создание актов внешнего контроля (АВК) для всех уникальных материалов из таблицы
' ===================================================================================================
Public Sub создать_АВК(control As IRibbonControl)
    Dim arr As Variant, arr1 As Variant
    Dim a As Variant
    
    ' Получаем все ID материалов и оставляем только уникальные
    arr = Range("Таблица_т_АВК[id материала]")
    arr1 = UniqueValuesFromArray(arr, 1)
    
    ' Вызываем основную функцию создания АВК
    Call создать_АВК_Общий(arr1, False)
End Sub

' ===================================================================================================
' Макрос: создать_АВК_выделенные
' Описание: Создание актов внешнего контроля (АВК) только для выделенных строк в таблице
' ===================================================================================================
Public Sub создать_АВК_выделенные(control As IRibbonControl)
    Dim selectedRange As Range
    Dim tbl As ListObject
    Dim idCollection As Collection
    Dim idArray() As Variant
    Dim i As Long
    Dim idValue As Variant
    Dim idColumnIndex As Long
    
    On Error GoTo ErrorHandler
    
    ' Получаем таблицу т_Материалы (где происходит выделение)
    Set tbl = ActiveSheet.ListObjects("т_Материалы")
    
    ' Проверяем, что есть выделение
    If Selection Is Nothing Then
        MsgBox "Выделите строки в таблице т_Материалы для создания АВК.", vbExclamation, "Нет выделения"
        Exit Sub
    End If
    
    ' Получаем диапазон выделенных строк в таблице т_Материалы
    Set selectedRange = Intersect(Selection, tbl.DataBodyRange)
    
    If selectedRange Is Nothing Then
        MsgBox "Выделите строки в таблице т_Материалы для создания АВК.", vbExclamation, "Нет выделения"
        Exit Sub
    End If
    
    ' Находим индекс столбца "id материала" в таблице т_Материалы
    idColumnIndex = 0
    For i = 1 To tbl.ListColumns.Count
        If tbl.ListColumns(i).Name = "id материала" Then
            idColumnIndex = i
            Exit For
        End If
    Next i
    
    If idColumnIndex = 0 Then
        MsgBox "Не найден столбец 'id материала' в таблице т_Материалы.", vbCritical, "Ошибка"
        Exit Sub
    End If
    
    ' Собираем уникальные ID из выделенных строк
    Set idCollection = New Collection
    
    ' Проходим по строкам выделенного диапазона
    For i = 1 To selectedRange.Rows.Count
        ' Получаем ID материала из столбца "id материала" для соответствующей строки
        Dim currentRow As Long
        currentRow = selectedRange.Cells(i, 1).row - tbl.DataBodyRange.row + 1
        idValue = tbl.DataBodyRange(currentRow, idColumnIndex).value
        
        ' Добавляем в коллекцию только непустые значения
        If idValue <> "" Then
            On Error Resume Next
            idCollection.Add idValue, CStr(idValue)
            On Error GoTo ErrorHandler
        End If
    Next i
    
    ' Проверяем, что нашли ID
    If idCollection.Count = 0 Then
        MsgBox "В выделенных строках не найдены материалы для создания АВК." & vbNewLine & _
               "Убедитесь, что выделили строки в таблице т_Материалы.", vbInformation, "Нет данных"
        Exit Sub
    End If
            
    ' Преобразуем коллекцию в массив
    ReDim idArray(1 To idCollection.Count)
    For i = 1 To idCollection.Count
        idArray(i) = idCollection(i)
    Next i
    
    ' Вызываем основную функцию создания АВК (без проверки флага "Создать АВК")
    Call создать_АВК_Общий(idArray, True)
    
    Exit Sub
    
ErrorHandler:
    MsgBox "Ошибка при обработке выделенных строк: " & Err.Description, vbCritical, "Ошибка"
End Sub

' ===================================================================================================
' Функция: создать_АВК_Общий
' Описание: Общая функция создания АВК для переданного массива ID материалов
' Параметры: arrIDs - массив уникальных ID материалов
' ===================================================================================================
Private Sub создать_АВК_Общий(arrIDs As Variant, Optional skipFlagCheck As Boolean = False)
    ' Объявление переменных
    Dim a As Variant
    Dim WA As Object, WD As Object
    Dim Dict As Object
    Dim k As Object
    Dim element As Variant
    
    Dim новаяПапка As String
    Dim имяФайлаШаблона As String, названиеАВК As String
    Dim путьШаблона As String, создатьАВК As String
    Dim fileName As String, РД As String
    Dim дата_акта As String, материал As String, номер_партии As String
    
    On Error GoTo ErrorHandler
    
    ' Обновляем данные в таблице
    ОбновитАВК
    
    ' Подготовка путей и папок
    новаяПапка = NewFolderAVKName & Application.PathSeparator
    имяФайлаШаблона = "[шаблоны]\" & "АВК" & ".docx"
    путьШаблона = Replace(ThisWorkbook.fullName, ThisWorkbook.Name, имяФайлаШаблона)
    
    ' Проверяем существование шаблона
    If Dir(путьШаблона) = "" Then
        MsgBox "Не найден файл шаблона:" & vbNewLine & путьШаблона, vbCritical, "Ошибка"
        Exit Sub
        End If
    
    ' Инициализация прогресс-бара
    Call Show_PrBar_Or_No(UBound(arrIDs) + 1, "Создаём акты...")
    If bShowBar Then Call MyProgresBar
    
    ' Создание приложения Word
    Set WA = CreateObject("Word.Application")
    WA.visible = False
    
    ' Цикл по всем ID материалов
    For Each a In arrIDs
        If bShowBar Then Call MyProgresBar
        a = CStr(a)
        ' Проверяем, нужно ли создавать АВК для этого материала
        If Not skipFlagCheck Then
            создатьАВК = VLookupByName(a, "Таблица_т_АВК", "id материала", "Создать АВК")
        End If
        
        If a <> "" And (skipFlagCheck Or создатьАВК <> "") Then
            ' Получаем название материала и формируем имя файла
            названиеАВК = VLookupByName(a, "Таблица_т_АВК", "id материала", "Название материала")
            fileName = новаяПапка & Format(a, "000") & "_" & Left(Replace_symbols(названиеАВК), 20) & ".docx"
            
            ' Копируем шаблон и открываем документ
            FileCopy путьШаблона, fileName
            Set WD = WA.Documents.Open(fileName)
            
            ' Создаём словарь для замены закладок
            Set Dict = CreateObject("Scripting.Dictionary")
            
            ' Заполнение словаря данными
            Call ЗаполнитьСловарь(Dict, a)
            
            ' Заполнение закладок в документе Word
            Set k = WD.bookmarks
            On Error Resume Next
            For Each element In Dict
                If Not k.Item(element) Is Nothing Then
                    k.Item(element).Range.Text = Dict.Item(element)
                End If
            Next
            On Error GoTo ErrorHandler
    
    ' Сохранение и закрытие документа
            WD.SaveAs fileName
            WD.Close True
        End If
    Next a
    
    ' Завершение работы
    WA.Quit True
    If bShowBar Then Unload frmStatusBar
    Shell "explorer.exe" & " " & новаяПапка, vbNormalFocus
    
    Exit Sub
    
ErrorHandler:
    ' Обработка ошибок
    Select Case Err.Number
        Case 5356    ' Файл уже открыт
            MsgBox "Закройте файл" & vbNewLine & fileName & vbNewLine & "и повторите попытку.", _
                   vbOKOnly + vbExclamation, "Ошибка создания АВК"
            If bShowBar Then Unload frmStatusBar
            If Not WA Is Nothing Then WA.Quit False
            
        Case 5981    ' Файл защищен
            Error5981.show
            If bShowBar Then Unload frmStatusBar
            If Not WA Is Nothing Then WA.Quit False
            
        Case Else
            MsgBox "Ошибка при создании АВК:" & vbNewLine & _
                   "Номер: " & Err.Number & vbNewLine & _
                   "Описание: " & Err.Description, vbCritical, "Ошибка"
            If bShowBar Then Unload frmStatusBar
            If Not WA Is Nothing Then WA.Quit False
    End Select
End Sub

' ===================================================================================================
' Функция: ЗаполнитьСловарь
' Описание: Заполнение словаря всеми данными для замены закладок в документе Word
' ===================================================================================================
Private Sub ЗаполнитьСловарь(Dict As Object, idМатериала As Variant)
    ' Получаем данные из таблицы
    Dim РД As String, дата_акта As String, материал As String, номер_партии As String
    
    РД = VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Шифр РД")
    дата_акта = VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Дата АВК")
    материал = VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Название материала")
    номер_партии = VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Номер партии")
    
    ' Форматируем номер партии
    If номер_партии <> "" Then
        номер_партии = ", " & номер_партии
    End If
    
    ' Организации
    Dict.Add "заказчик", Range("наименование_заказчика").value
    Dict.Add "Генеральный_подрядчик", Range("наименование_генподрядчика").value
    Dict.Add "Субподрядчик", Range("наименование_подрядчика").value
    Dict.Add "Объект", Range("название_объекта_АВК").value
    Dict.Add "привязка", VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Привязка")
    Dict.Add "Код_строительства", Range("АВК_код_строительства").value
    Dict.Add "Участок", VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Участок")
    
    ' Должности
    Dict.Add "ГП_должность", Range("АВК_ГП_должность").value
    Dict.Add "СК_должность", Range("АВК_СК_должность").value
    Dict.Add "Зак_должность", Range("АВК_Зак_должность").value
    Dict.Add "Иное_должность", Range("АВК_должность_иной1").value
    Dict.Add "ГП_должность2", Range("АВК_ГП_должность").value
    Dict.Add "СК_должность2", Range("АВК_СК_должность").value
    Dict.Add "Зак_должность2", Range("АВК_Зак_должность").value
    Dict.Add "Иное_должность2", Range("АВК_должность_иной1").value
    
    ' ФИО
    Dict.Add "ГП_ФИО", Range("ФИО_ГП_АВК").value
    Dict.Add "СК_ФИО", Range("ФИО_СК_АВК").value
    Dict.Add "Зак_ФИО", Range("ФИО_Зак_АВК").value
    Dict.Add "Иное_ФИО", Range("ФИО_Ин1_АВК").value
    Dict.Add "ГП_ФИО1", Range("ФИО_ГП_АВК").value
    Dict.Add "СК_ФИО1", Range("ФИО_СК_АВК").value
    Dict.Add "Зак_ФИО1", Range("ФИО_Зак_АВК").value
    Dict.Add "Иное_ФИО1", Range("ФИО_Ин1_АВК").value
    
    ' Проект
    Dict.Add "Проект", РД
    Dict.Add "проект2", РД
    Dict.Add "проект3", РД
    Dict.Add "шифр_рд2", РД
    
    ' Материал
    Dict.Add "Название_материала", материал
    Dict.Add "Название_материала2", материал
    Dict.Add "Название_материала3", материал
    Dict.Add "наименование_изделий", материал & " в кол-ве " & _
             VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Объём") & " " & _
             VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Ед. изм.") & номер_партии
    
    ' Сертификаты
    Dict.Add "Сборка_сертификатов", VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Сертификат")
    Dict.Add "сборка2", VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Сертификат")
    
    ' Даты
    Dict.Add "Дата_акта", дата_акта
    Dict.Add "дата1", дата_акта
    Dict.Add "дата2", дата_акта
    Dict.Add "дата3", дата_акта
    Dict.Add "дата4", дата_акта
    
    ' Технические характеристики
    Dict.Add "сплошной", VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Вид осмотра")
    Dict.Add "геом_размеры", VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Геом. размеры")
    Dict.Add "ТУ", VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "ТУ")
    Dict.Add "хар_ки", VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Соответствие по")
    Dict.Add "кол_во", VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Объём")
    Dict.Add "едизм", VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Ед. изм.")
    Dict.Add "находится", VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Ед. изм.")
    Dict.Add "номер_акта", VLookupByName(idМатериала, "Таблица_т_АВК", "id материала", "Номер АВК")
End Sub

' ===================================================================================================
' Функция: VLookupByName
' Описание: Поиск значения в таблице по названиям столбцов (аналог ВПР с именами столбцов)
' Параметры:
'   - lookup_value: значение для поиска
'   - table_name: имя таблицы Excel
'   - lookup_column_name: название столбца для поиска
'   - return_column_name: название столбца для возврата значения
' Возвращает: найденное значение или пустую строку при ошибке
' ===================================================================================================
Function VLookupByName(lookup_value As Variant, table_name As String, lookup_column_name As String, return_column_name As String) As Variant
    On Error GoTo ErrorHandler
    
    Dim tbl As ListObject
    Dim lookup_col_index As Long
    Dim return_col_index As Long
    Dim i As Long
    Dim found_row As Long
    
    ' Получаем таблицу по имени
    Set tbl = Range(table_name).ListObject
    
    ' Находим индексы столбцов
    lookup_col_index = 0
    return_col_index = 0
    
    For i = 1 To tbl.ListColumns.Count
        If tbl.ListColumns(i).Name = lookup_column_name Then
            lookup_col_index = i
        End If
        If tbl.ListColumns(i).Name = return_column_name Then
            return_col_index = i
        End If
    Next i
    
    ' Проверяем, что столбцы найдены
    If lookup_col_index = 0 Or return_col_index = 0 Then
        VLookupByName = ""
        Exit Function
    End If

    ' Ищем строку с нужным значением
    found_row = 0
    For i = 1 To tbl.ListRows.Count
        If tbl.DataBodyRange(i, lookup_col_index).value = lookup_value Then
            found_row = i
            Exit For
        End If
    Next i
    
    ' Если строка найдена, возвращаем значение
    If found_row > 0 Then
        VLookupByName = tbl.DataBodyRange(found_row, return_col_index).value
        If IsEmpty(VLookupByName) Then VLookupByName = ""
    Else
        VLookupByName = ""
    End If

    Exit Function
    
ErrorHandler:
    VLookupByName = ""
End Function





