Attribute VB_Name = "mod_02_ActsCommon"
Option Explicit

' =============================================================================
' ОБЩИЙ МОДУЛЬ ДЛЯ СОЗДАНИЯ АКТОВ
' Содержит общие функции и процедуры для всех типов актов
' =============================================================================

' =============================================================================
' ТИПЫ ДАННЫХ
' =============================================================================

' Структура для хранения данных акта
Public Type actData
    id_act As String
    номер_по_порядку As Integer
    row As Range
    новаяПапка As String
    WA As Object
    номерАкта As String
    названиеРабот As String
    имяАкта As String
    fileName As String
    типАкта As String
    приложения_вручную As String
    pdfFileName As String
End Type

' =============================================================================
' ОСНОВНЫЕ ФУНКЦИИ СОЗДАНИЯ АКТОВ
' =============================================================================

' Инициализация данных акта
Public Function InitializeActData(id_act As String, номер_по_порядку As Integer, row As Range, новаяПапка As String, WA As Object) As actData
    Dim actData As actData
    
    With actData
        .id_act = id_act
        .номер_по_порядку = номер_по_порядку
        Set .row = row
        .новаяПапка = новаяПапка
        Set .WA = WA
        .типАкта = row.Cells(Range("т_База_актов[Тип]").column).value
        .номерАкта = GetActNumber(row.row)
        .названиеРабот = Left(row.Cells(Range("т_База_актов[Автоназвание работ]").column), 30)
        .имяАкта = Format(номер_по_порядку, "000") & "_" & Replace_symbols(Replace(.типАкта, "_старый", "") & " " & .номерАкта)
        .fileName = новаяПапка & .имяАкта & "_" & Replace_symbols(.названиеРабот) & ".docx"
        .приложения_вручную = row.Cells(Range("т_База_актов[Приложения (вручную)]").column)
    End With
    
    InitializeActData = actData
End Function

' Создание Word документа из шаблона
Public Function CreateWordDocument(actData As actData) As Object
    Dim WD As Object
    Dim путьШаблона As String
    Dim имяФайлаШаблона As String
    
    имяФайлаШаблона = "[шаблоны]\" & actData.типАкта & ".docx"
    путьШаблона = Replace(ThisWorkbook.fullName, ThisWorkbook.Name, имяФайлаШаблона)
    
    ' Проверка существования шаблона
    If Not ПроверкаШаблона(путьШаблона, actData.типАкта) Then
        Set CreateWordDocument = Nothing
        Exit Function
    End If
    
    ' Копирование и открытие файла
    FileCopy путьШаблона, actData.fileName
    Set WD = actData.WA.Documents.Open(actData.fileName)
    
    Set CreateWordDocument = WD
End Function

' Сохранение и закрытие Word документа
Public Sub SaveAndCloseDocument(WD As Object, actData As actData)
    On Error Resume Next
    
    WD.Save
    
    ' Создание PDF если включена настройка
    If НАСТР_Создать_ПДФ = "да" Then
        actData.pdfFileName = Left(actData.fileName, InStrRev(actData.fileName, ".") - 1) & ".pdf"
        WD.ExportAsFixedFormat OutputFileName:=actData.pdfFileName, ExportFormat:=17
    End If
    
    WD.Close False
End Sub

' =============================================================================
' ФУНКЦИИ ДЛЯ ЗАПОЛНЕНИЯ СЛОВАРЯ ДАННЫМИ
' =============================================================================

' Добавление основных данных акта в словарь
Public Sub AddBasicActData(Dict As Object, actData As actData)
    With actData.row
        Dict.Add "Номер_акта", actData.номерАкта
        Dict.Add "Наименование_объекта", Range("название_объекта").value & " " & Range("адрес_объекта").value
        Dict.Add "реквизиты_заказчика", Range("наименование_заказчика").value & ". " & Range("реквизиты_заказчика").value
        Dict.Add "реквизиты_генподрядчика", Range("наименование_генподрядчика").value & ". " & Range("реквизиты_генподрядчика").value
        Dict.Add "реквизиты_проектировщика", Range("наименование_проектировщика").value & ". " & Range("реквизиты_проектировщика").value
        Dict.Add "реквизиты_подрядчика", Range("наименование_подрядчика").value & ". " & Range("реквизиты_подрядчика").value
        Dict.Add "Наименование_работ", .Cells(Range("т_База_актов[Автоназвание работ]").column).value
        Dict.Add "Наименование_последующих_работ", .Cells(Range("т_База_актов[Последующие работы]").column).value
        
        
        'Dict.Add "Наим_пр_докум", .Cells(Range("т_База_актов[Проектная / рабочая документация]").column).value

        
        Dict.Add "Доп_сведения", .Cells(Range("т_База_актов[Дополнительные сведения]").column).value
        Dict.Add "экз", .Cells(Range("т_База_актов[Кол-во экз.]").column).value
        Dict.Add "нагрузка", .Cells(Range("т_База_актов[% нагрузки от проектной]").column).value
        Dict.Add "условия", .Cells(Range("т_База_актов[условия полного нагружения]").column).value
    End With
End Sub

' Добавление дат в словарь
Public Sub AddDateData(Dict As Object, actData As actData, Optional includeStartDate As Boolean = True, Optional includeEndDate As Boolean = True)
    Dim датаНачала As Date
    Dim датаОкончания As Date
    Dim датаАкта As Date
    
    With actData.row
        If includeStartDate Then
            датаНачала = .Cells(Range("т_База_актов[Дата начала]").column).value
            If датаНачала > 0 Then
                Dict.Add "день_н", Format(датаНачала, "dd")
                Dict.Add "месяц_н", GetMonthString(датаНачала)
                Dict.Add "год_н", Format(датаНачала, "yyyy")
            Else
                Dict.Add "день_н", ""
                Dict.Add "месяц_н", ""
                Dict.Add "год_н", ""
            End If
        End If
        
        If includeEndDate Then
            датаОкончания = .Cells(Range("т_База_актов[Дата окончания]").column).value
            If датаОкончания > 0 Then
                Dict.Add "день_о", Format(датаОкончания, "dd")
                Dict.Add "месяц_о", GetMonthString(датаОкончания)
                Dict.Add "год_о", Format(датаОкончания, "yyyy")
            Else
                Dict.Add "день_о", ""
                Dict.Add "месяц_о", ""
                Dict.Add "год_о", ""
            End If
        End If
        
        датаАкта = .Cells(Range("т_База_актов[Дата акта]").column).value
        If датаАкта > 0 Then
            Dict.Add "день_а", Format(датаАкта, "dd")
            Dict.Add "год_а", Format(датаАкта, "yyyy")
            Dict.Add "месяц_а", GetMonthString(датаАкта)
        Else
            Dict.Add "день_а", ""
            Dict.Add "год_а", ""
            Dict.Add "месяц_а", ""
        End If
    End With
End Sub

' Добавление данных о людях в словарь
Public Sub AddPeopleData(Dict As Object, actData As actData)
    Dim id_СК_заказчик As String
    Dim id_Генподрядчик As String
    Dim id_СК_Генподрядчика As String
    Dim id_Подрядчик As String
    Dim id_Авторский_надзор As String
    Dim id_Иное1 As String
    Dim id_Иное2 As String
    Dim id_Иное3 As String
    
    With actData.row
        id_СК_заказчик = ExtractId(.Cells(Range("т_База_актов[СК Заказчика]").column).value)
        id_Генподрядчик = ExtractId(.Cells(Range("т_База_актов[Генподрядчик]").column).value)
        id_СК_Генподрядчика = ExtractId(.Cells(Range("т_База_актов[СК Генподрядчика]").column).value)
        id_Подрядчик = ExtractId(.Cells(Range("т_База_актов[Подрядчик]").column).value)
        id_Авторский_надзор = ExtractId(.Cells(Range("т_База_актов[Авторский надзор]").column).value)
        id_Иное1 = ExtractId(.Cells(Range("т_База_актов[Иное лицо 1]").column).value)
        id_Иное2 = ExtractId(.Cells(Range("т_База_актов[Иное лицо 2]").column).value)
        id_Иное3 = ExtractId(.Cells(Range("т_База_актов[Иное лицо 3]").column).value)
    End With
    
    ' Добавление должностей
    Dict.Add "Должность_ТНЗ", getPeople(id_СК_заказчик)
    Dict.Add "Должность_Г", getPeople(id_Генподрядчик)
    Dict.Add "Должность_ТНГ", getPeople(id_СК_Генподрядчика)
    Dict.Add "Должность_Пд", getPeople(id_Подрядчик)
    Dict.Add "Должность_Пр", getPeople(id_Авторский_надзор)
    Dict.Add "Должность_И1", getPeople(id_Иное1)
    Dict.Add "Должность_И2", getPeople(id_Иное2)
    Dict.Add "Должность_И3", getPeople(id_Иное3)
    
    ' Добавление ФИО
    Dict.Add "ФИО_ТНЗ", getFIO(id_СК_заказчик)
    Dict.Add "ФИО_Г", getFIO(id_Генподрядчик)
    Dict.Add "ФИО_ТНГ", getFIO(id_СК_Генподрядчика)
    Dict.Add "ФИО_Пд", getFIO(id_Подрядчик)
    Dict.Add "ФИО_Пр", getFIO(id_Авторский_надзор)
    Dict.Add "ФИО_И1", getFIO(id_Иное1)
    Dict.Add "ФИО_И2", getFIO(id_Иное2)
    Dict.Add "ФИО_И3", getFIO(id_Иное3)
    
    ' Добавление названия исполнителя
    If actData.row.Cells(Range("т_База_актов[Подрядчик]").column).value <> "" Then
        Dict.Add "н_исполнителя", getCompany(id_Подрядчик)
    Else
        Dict.Add "н_исполнителя", getCompany(id_Генподрядчик)
    End If
End Sub

' =============================================================================
' ФУНКЦИИ ДЛЯ УДАЛЕНИЯ ЛИШНИХ СТРОК В ДОКУМЕНТЕ
' =============================================================================

' Удаление строк с закладками для генподрядчика
Public Sub RemoveGeneralContractorRows(WD As Object, actData As actData)
    If НАСТР_удал_ГП = "да" Then
        If actData.row.Cells(Range("т_База_актов[Генподрядчик]").column).value = "" Then
            On Error Resume Next
            WD.bookmarks("Должность_Г").Range.Tables(1).Delete
            WD.bookmarks("ФИО_Г").Range.Tables(1).Delete
            On Error GoTo 0
        End If
    End If
End Sub

' Удаление строк с закладками для СК генподрядчика
Public Sub RemoveGeneralContractorSKRows(WD As Object, actData As actData)
    If НАСТР_удал_СКГП = "да" Then
        If actData.row.Cells(Range("т_База_актов[СК Генподрядчика]").column).value = "" Then
            On Error Resume Next
            WD.bookmarks("Должность_ТНГ").Range.Tables(1).Delete
            WD.bookmarks("ФИО_ТНГ").Range.Tables(1).Delete
            On Error GoTo 0
        End If
    End If
End Sub

' Удаление строк с закладками для авторского надзора
Public Sub RemoveAuthorSupervisionRows(WD As Object, actData As actData)
    If НАСТР_удал_АН = "да" Then
        If actData.row.Cells(Range("т_База_актов[Авторский надзор]").column).value = "" Then
            On Error Resume Next
            WD.bookmarks("Должность_Пр").Range.Tables(1).Delete
            WD.bookmarks("ФИО_Пр").Range.Tables(1).Delete
            On Error GoTo 0
        End If
    End If
End Sub

' Удаление строк с закладками для подрядчика
Public Sub RemoveContractorRows(WD As Object, actData As actData)
    If НАСТР_удал_Подр = "да" Then
        If actData.row.Cells(Range("т_База_актов[Подрядчик]").column).value = "" Then
            On Error Resume Next
            WD.bookmarks("Должность_Пд").Range.Tables(1).Delete
            WD.bookmarks("ФИО_Пд").Range.Tables(1).Delete
            On Error GoTo 0
        End If
    End If
End Sub

' Удаление строк с закладками для иных лиц
Public Sub RemoveOtherPersonsRows(WD As Object, actData As actData)
    If НАСТР_удал_Иное = "да" Then
        If actData.row.Cells(Range("т_База_актов[Иное лицо 1]").column).value = "" Then
            On Error Resume Next
            WD.bookmarks("Должность_И1").Range.Tables(1).Delete
            WD.bookmarks("ФИО_И1").Range.Tables(1).Delete
            On Error GoTo 0
        End If
    End If
    
    ' Удаление строк для иных лиц 2 и 3 (всегда удаляются если пустые)
    If actData.row.Cells(Range("т_База_актов[Иное лицо 2]").column).value = "" Then
        On Error Resume Next
        WD.bookmarks("Должность_И2").Range.Tables(1).Delete
        WD.bookmarks("ФИО_И2").Range.Tables(1).Delete
        On Error GoTo 0
    End If
    
    If actData.row.Cells(Range("т_База_актов[Иное лицо 3]").column).value = "" Then
        On Error Resume Next
        WD.bookmarks("Должность_И3").Range.Tables(1).Delete
        WD.bookmarks("ФИО_И3").Range.Tables(1).Delete
        On Error GoTo 0
    End If
End Sub

' Удаление всех лишних строк
Public Sub RemoveUnnecessaryRows(WD As Object, actData As actData)
    Call RemoveGeneralContractorRows(WD, actData)
    Call RemoveGeneralContractorSKRows(WD, actData)
    Call RemoveAuthorSupervisionRows(WD, actData)
    Call RemoveContractorRows(WD, actData)
    Call RemoveOtherPersonsRows(WD, actData)
End Sub

' =============================================================================
' ФУНКЦИИ ДЛЯ ЗАПОЛНЕНИЯ ЗАКЛАДОК В ДОКУМЕНТЕ
' =============================================================================

' Заполнение закладок в Word документе
Public Sub FillBookmarks(WD As Object, Dict As Object, actData As actData)
    If bShowBar Then Call MyProgresBar(actData.имяАкта)
    
    Dim k As Object
    Dim element As Variant
    Set k = WD.bookmarks
    
    On Error Resume Next
    For Each element In Dict
        If Not k.Item(element) Is Nothing Then
            k.Item(element).Range.Text = Dict.Item(element)
        End If
    Next
    On Error GoTo 0
End Sub

' =============================================================================
' ФУНКЦИИ ДЛЯ КОПИРОВАНИЯ ПРИЛАГАЕМЫХ ФАЙЛОВ
' =============================================================================

' Копирование прилагаемых файлов для АОСР
Public Sub CopyAttachmentsForAOSR(actData As actData)
    Dim isp_id As Variant
    Dim protocols_id As Variant
    Dim materials_id As Variant
    
    With actData.row
        isp_id = ExtractAllIds(.Cells(Range("т_База_актов[Исполнительные схемы]").column).value)
        Call CopyAndRenameFiles("1_Схемы", isp_id, actData.новаяПапка, actData.номер_по_порядку)
        
        protocols_id = ExtractAllIds(.Cells(Range("т_База_актов[Результаты экспертиз, обследований, лабораторных и иных испытаний]").column).value)
        Call CopyAndRenameFiles("2_Протоколы", protocols_id, actData.новаяПапка, actData.номер_по_порядку)
        
        materials_id = ExtractAllIds(.Cells(Range("т_База_актов[Материалы]").column).value)
        Call CopyAndRenameFiles("3_Материалы", materials_id, actData.новаяПапка, actData.номер_по_порядку)
    End With
End Sub

' =============================================================================
' ВСПОМОГАТЕЛЬНЫЕ ФУНКЦИИ
' =============================================================================

' Получение строки месяца
Public Function GetMonthString(dateValue As Date) As String
    GetMonthString = GetMonth(Month(dateValue))
End Function

' Проверка существования шаблона
Public Function ПроверкаШаблона(путьШаблона As String, типАкта As String) As Boolean
    If Dir(путьШаблона) = "" Then
        ПроверкаШаблона = False
        MsgBox "Не найден файл шаблона " & типАкта & ".docx." & vbCrLf & vbCrLf _
                & "1) Проверьте, что в папке [Шаблоны] лежит файл " & типАкта & ".docx." & vbCrLf & vbCrLf _
                & "2) Вся папка с программой не должна лежать в облачной папке OneDrive." & vbCrLf & vbCrLf & "Акт " & типАкта & " не будет создан.", vbExclamation, "Не найден файл шаблона"
    Else
        ПроверкаШаблона = True
    End If
End Function

' Обработка ошибок при создании актов
Public Sub HandleActCreationError(Err As ErrObject, типАкта As String)
    If Err.Number = 70 Then
        MsgBox "Открыт файл шаблона " & типАкта & ".docx. Закройте его и запустите создание актов снова.", vbCritical, "Ошибка доступа к шаблону"
    Else
        MsgBox "Произошла ошибка: " & Err.Description, vbCritical, "Ошибка " & Err.Number
    End If
End Sub


