Attribute VB_Name = "mod_05_ActsAOUSITO"
Option Explicit

' =============================================================================
' МОДУЛЬ ДЛЯ СОЗДАНИЯ АКТОВ АОУСИТО (Акты освидетельствования устройств систем инженерно-технического обеспечения)
' =============================================================================

' =============================================================================
' ОСНОВНАЯ ФУНКЦИЯ СОЗДАНИЯ АКТА АОУСИТО
' =============================================================================

Public Sub СоздатьАктАОУСИТО(id_act As String, номер_по_порядку As Integer, row As Range, новаяПапка As String, WA As Object)
    Dim actData As actData
    Dim WD As Object
    Dim Dict As Object
    
    ' Инициализация данных акта
    actData = InitializeActData(id_act, номер_по_порядку, row, новаяПапка, WA)
    
    ' Создание Word документа
    Set WD = CreateWordDocument(actData)
    If WD Is Nothing Then Exit Sub
    
    ' Создание словаря для данных
    Set Dict = CreateObject("Scripting.Dictionary")
    
    On Error GoTo errMsg
    
    ' Удаление лишних строк
    Call RemoveUnnecessaryRowsAOUSITO(WD, actData)
    
    ' Заполнение словаря данными
    Call FillAOUSITOData(Dict, actData)
    
    ' Заполнение закладок в документе
    Call FillBookmarks(WD, Dict, actData)
    
    ' Сохранение и закрытие документа
    Call SaveAndCloseDocument(WD, actData)
    
    Exit Sub
    
errMsg:
    Call HandleActCreationError(Err, actData.типАкта)
End Sub

' =============================================================================
' ФУНКЦИИ ДЛЯ УДАЛЕНИЯ ЛИШНИХ СТРОК В АОУСИТО
' =============================================================================

' Удаление лишних строк для АОУСИТО
Private Sub RemoveUnnecessaryRowsAOUSITO(WD As Object, actData As actData)
    ' Удаление строк по назначению
    If actData.row.Cells(Range("т_База_актов[использование по назначению]").column).value <> "да" Then
        On Error Resume Next
        WD.bookmarks("по_назначению").Range.Tables(1).Delete
        On Error GoTo 0
    End If
    
    ' Удаление строк нагрузки
    If actData.row.Cells(Range("т_База_актов[% нагрузки от проектной]").column).value = "" Then
        On Error Resume Next
        WD.bookmarks("нагрузка").Range.Tables(1).Delete
        On Error GoTo 0
    End If
    
    ' Удаление строк последующих работ
    If actData.row.Cells(Range("т_База_актов[Последующие работы]").column).value = "" And InStr(actData.row.Cells(Range("т_База_актов[Тип]").column).value, "АООК") > 0 Then
        On Error Resume Next
        WD.bookmarks("Наименование_последующих_работ").Range.Tables(1).Delete
        On Error GoTo 0
    End If
    
    ' Удаление строк условий
    If actData.row.Cells(Range("т_База_актов[условия полного нагружения]").column).value = "" Then
        On Error Resume Next
        WD.bookmarks("условия").Range.Tables(1).Delete
        On Error GoTo 0
    End If
    
    ' Удаление строк подрядчика
    If actData.row.Cells(Range("т_База_актов[Подрядчик]").column).value = "" Then
        On Error Resume Next
        WD.bookmarks("Должность_Пд").Range.Tables(1).Delete
        On Error GoTo 0
    End If
    
    ' Удаление строк авторского надзора
    If actData.row.Cells(Range("т_База_актов[Авторский надзор]").column).value = "" Then
        On Error Resume Next
        WD.bookmarks("Должность_Пр").Range.Tables(1).Delete
        WD.bookmarks("ФИО_Пр").Range.Tables(1).Delete
        On Error GoTo 0
    End If
End Sub

' =============================================================================
' ФУНКЦИИ ДЛЯ ЗАПОЛНЕНИЯ ДАННЫХ АОУСИТО
' =============================================================================

' Заполнение словаря данными для АОУСИТО
Private Sub FillAOUSITOData(Dict As Object, actData As actData)
    Dim tMaterials As String
    Dim tScemas As String
    Dim tProtocols As String
    Dim nReestr As String
    Dim проекты_АОСР As String
    Dim снип As String
    Dim ту As String
    Dim число_схем_и_протоколов_АОСР As Integer
    Dim начало As Date
    Dim окончание As Date
    Dim датаАкта As Date
    
    ' Добавление основных данных
    Call AddBasicActData(Dict, actData)
    
    ' Получение данных из запросов
    проекты_АОСР = НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[Проект]")
    снип = НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[СНИП]")
    ту = actData.row.Cells(Range("т_База_актов[Последующие работы]").column).value
    
    ' Добавление специфичных для АОУСИТО данных
    Dict.Add "Проекты_АОСР", проекты_АОСР
    Dict.Add "Акты_ОСР", НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[Акты]")
    Dict.Add "Протоколы_АООК", НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[Протоколы_АООК]")
    Dict.Add "Выполнено_с_АОСР", Combine_Values("; ", True, ту, снип, проекты_АОСР)
    Dict.Add "ТУ", ту
    Dict.Add "ТУ2", ту
    
    ' Обработка материалов
    nReestr = 1
    If Range("АООК_перечислитьМатериалы") = "нет" Then
        Dict.Add "Материалы_АОСР", НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[Материалы АОСР]")
    Else
        tMaterials = "Реестр документов, подтверждающих качество и безопасность материалов"
        Dict.Add "Материалы_АОСР", tMaterials
        createReestrMaterials actData.row.row, actData.новаяПапка, actData.имяАкта, nReestr
        nReestr = nReestr + 1
    End If
    
    ' Обработка схем и протоколов
    число_схем_и_протоколов_АОСР = НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[Число протоколов АОСР]") + НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[Число схем]")
    
    If число_схем_и_протоколов_АОСР > 5 And Range("СоздатьРеестрСхемАООК_АОСР").value = "да" Then
        createReestrPril actData.row.row, actData.новаяПапка, actData.имяАкта, nReestr
        Dict.Add "Протоколы_АОСР", "Реестр документов, подтверждающих соответствие конструкций предъявляемым к ним требованиям"
        Dict.Add "Исполнительные_схемы_АОСР", "Реестр документов, подтверждающих соответствие конструкций предъявляемым к ним требованиям"
        Dict.Add "Приложения_АООК", Combine_Values("; ", True, Dict.Item("Протоколы_АОСР"), Dict.Item("Протоколы_АООК"), actData.приложения_вручную)
    Else
        Dict.Add "Протоколы_АОСР", НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[Протоколы_АОСР]")
        Dict.Add "Исполнительные_схемы_АОСР", НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[Схемы]")
        Dict.Add "Приложения_АООК", Combine_Values("; ", True, Dict.Item("Протоколы_АОСР"), Dict.Item("Исполнительные_схемы_АОСР"), actData.приложения_вручную)
    End If
    
    ' Обработка дат
    If actData.row.Cells(Range("т_База_актов[АООК]").column).value = "" Then
        начало = actData.row.Cells(Range("т_База_актов[Дата начала]").column).value
        окончание = actData.row.Cells(Range("т_База_актов[Дата окончания]").column).value
    Else
        начало = НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[Начало]")
        окончание = НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[Окончание]")
    End If
    
    датаАкта = actData.row.Cells(Range("т_База_актов[Дата акта]").column).value
    
    ' Добавление дат в словарь
    Call AddAOUSITODateData(Dict, начало, окончание, датаАкта)
    
    ' Добавление данных о людях
    Call AddPeopleData(Dict, actData)
End Sub

' =============================================================================
' ФУНКЦИИ ДЛЯ ОБРАБОТКИ ДАТ В АОУСИТО
' =============================================================================

' Добавление данных о датах для АОУСИТО
Private Sub AddAOUSITODateData(Dict As Object, начало As Date, окончание As Date, датаАкта As Date)
    ' Дата начала
    If начало > 0 Then
        Dict.Add "день_н", Format(начало, "dd")
        Dict.Add "месяц_н", GetMonth(Month(начало))
        Dict.Add "год_н", Format(начало, "yyyy")
    Else
        Dict.Add "день_н", ""
        Dict.Add "месяц_н", ""
        Dict.Add "год_н", ""
    End If
    
    ' Дата окончания
    If окончание > 0 Then
        Dict.Add "день_о", Format(окончание, "dd")
        Dict.Add "месяц_о", GetMonth(Month(окончание))
        Dict.Add "год_о", Format(окончание, "yyyy")
    Else
        Dict.Add "день_о", ""
        Dict.Add "месяц_о", ""
        Dict.Add "год_о", ""
    End If
    
    ' Дата акта
    If датаАкта > 0 Then
        Dict.Add "день_а", Format(датаАкта, "dd")
        Dict.Add "год_а", Format(датаАкта, "yyyy")
        Dict.Add "месяц_а", GetMonth(Month(датаАкта))
    Else
        Dict.Add "день_а", ""
        Dict.Add "год_а", ""
        Dict.Add "месяц_а", ""
    End If
End Sub

' =============================================================================
' ФУНКЦИИ ДЛЯ ОБРАБОТКИ МАТЕРИАЛОВ И ПРИЛОЖЕНИЙ В АОУСИТО
' =============================================================================

' Получение данных о материалах для АОУСИТО
Private Function GetAOUSITOMaterialsData(id_act As String) As String
    Dim tMaterials As String
    
    If Range("АООК_перечислитьМатериалы") = "нет" Then
        tMaterials = НайтиЗначение(id_act, "qАООК[id]", "qАООК[Материалы АОСР]")
    Else
        tMaterials = "Реестр документов, подтверждающих качество и безопасность материалов"
    End If
    
    GetAOUSITOMaterialsData = tMaterials
End Function

' Получение данных о схемах и протоколах для АОУСИТО
Private Function GetAOUSITOSchemasAndProtocolsData(id_act As String) As String
    Dim tScemas As String
    Dim tProtocols As String
    Dim число_схем_и_протоколов_АОСР As Integer
    
    число_схем_и_протоколов_АОСР = НайтиЗначение(id_act, "qАООК[id]", "qАООК[Число протоколов АОСР]") + НайтиЗначение(id_act, "qАООК[id]", "qАООК[Число схем]")
    
    If число_схем_и_протоколов_АОСР > 5 And Range("СоздатьРеестрСхемАООК_АОСР").value = "да" Then
        tScemas = "Реестр документов, подтверждающих соответствие конструкций предъявляемым к ним требованиям"
        tProtocols = "Реестр документов, подтверждающих соответствие конструкций предъявляемым к ним требованиям"
    Else
        tScemas = НайтиЗначение(id_act, "qАООК[id]", "qАООК[Схемы]")
        tProtocols = НайтиЗначение(id_act, "qАООК[id]", "qАООК[Протоколы_АОСР]")
    End If
    
    GetAOUSITOSchemasAndProtocolsData = Combine_Values("; ", True, tScemas, tProtocols)
End Function

' Создание реестра материалов для АОУСИТО
Private Sub CreateAOUSITOMaterialsRegistry(actData As actData, nReestr As String)
    If Range("АООК_перечислитьМатериалы") = "да" Then
        createReestrMaterials actData.row.row, actData.новаяПапка, actData.имяАкта, nReestr
    End If
End Sub

' Создание реестра приложений для АОУСИТО
Private Sub CreateAOUSITOAttachmentsRegistry(actData As actData, nReestr As String)
    Dim число_схем_и_протоколов_АОСР As Integer
    
    число_схем_и_протоколов_АОСР = НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[Число протоколов АОСР]") + НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[Число схем]")
    
    If число_схем_и_протоколов_АОСР > 5 And Range("СоздатьРеестрСхемАООК_АОСР").value = "да" Then
        createReestrPril actData.row.row, actData.новаяПапка, actData.имяАкта, nReestr
    End If
End Sub

' =============================================================================
' ВСПОМОГАТЕЛЬНЫЕ ФУНКЦИИ ДЛЯ АОУСИТО
' =============================================================================

' Получение данных о ТУ для АОУСИТО
Private Function GetAOUSITOTUData(actData As actData) As String
    GetAOUSITOTUData = actData.row.Cells(Range("т_База_актов[Последующие работы]").column).value
End Function

' Формирование данных о выполнении работ для АОУСИТО
Private Function GetAOUSITOWorkExecutionData(actData As actData) As String
    Dim ту As String
    Dim снип As String
    Dim проекты_АОСР As String
    
    ту = GetAOUSITOTUData(actData)
    снип = НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[СНИП]")
    проекты_АОСР = НайтиЗначение(actData.id_act, "qАООК[id]", "qАООК[Проект]")
    
    GetAOUSITOWorkExecutionData = Combine_Values("; ", True, ту, снип, проекты_АОСР)
End Function

