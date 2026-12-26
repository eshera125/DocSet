Attribute VB_Name = "mod_03_ActsAOSR"
Option Explicit

' =============================================================================
' МОДУЛЬ ДЛЯ СОЗДАНИЯ АКТОВ АОСР (Акты освидетельствования скрытых работ)
' =============================================================================

' =============================================================================
' ОСНОВНАЯ ФУНКЦИЯ СОЗДАНИЯ АКТА АОСР
' =============================================================================

Public Sub СоздатьАктАОСР(id_act As String, номер_по_порядку As Integer, row As Range, новаяПапка As String, WA As Object)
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
    
    'On Error GoTo errMsg
    
    ' Удаление лишних строк
    Call RemoveUnnecessaryRows(WD, actData)
    
    ' Заполнение словаря данными
    Call FillAOSRData(Dict, actData)
    
    ' Заполнение закладок в документе
    Call FillBookmarks(WD, Dict, actData)
    
    ' Сохранение и закрытие документа
    Call SaveAndCloseDocument(WD, actData)
    
    ' Копирование прилагаемых файлов
    Call CopyAttachmentsForAOSR(actData)
    
    Exit Sub
    
errMsg:
    Call HandleActCreationError(Err, actData.типАкта)
End Sub

' =============================================================================
' ФУНКЦИИ ДЛЯ ЗАПОЛНЕНИЯ ДАННЫХ АОСР
' =============================================================================

' Заполнение словаря данными для АОСР
Private Sub FillAOSRData(Dict As Object, actData As actData)
    Dim tMaterials As String
    Dim tMaterials_pril As String
    Dim tScemas As String
    Dim tProtocols As String
    Dim tAVK As String
    Dim nReestr As String
    Dim наим_пр_докум As String
    
    ' Добавление основных данных
    Call AddBasicActData(Dict, actData)
    
    ' Добавление дат
    Call AddDateData(Dict, actData)
    
    ' Обработка АВК
'    If НАСТР_АВК_В_АОСР = "да" Then
'        tAVK = НайтиЗначение(actData.id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[АВК]")
'    Else
'        tAVK = ""
'    End If
    
    ' Обработка материалов
    nReestr = 1
    If WorksheetFunction.CountIf(Range("qПриложенияМатериалы[id]"), actData.id_act) > 5 And НАСТР_СоздатьРеестрМатАОСР = "да" Then
        Call createReestrMaterials(actData.row.row, actData.новаяПапка, actData.имяАкта, nReestr)
        tMaterials = "Реестр документов, подтверждающих качество и безопасность материалов"
        tMaterials_pril = tMaterials
        nReestr = 2
    Else
        tMaterials = НайтиЗначение(actData.id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[Мат_серт]")
        'tMaterials = Combine_Values("; ", True, tAVK, tMaterials)
        
        If НАСТР_названия_мат_прил = "да" Then
            tMaterials_pril = НайтиЗначение(actData.id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[Мат_серт_перенос]")
        Else
            tMaterials_pril = НайтиЗначение(actData.id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[Сертификаты перенос]")
            'tMaterials_pril = Combine_Values("; ", True, tAVK, tMaterials_pril)
        End If
    End If
    
    ' Обработка схем и протоколов
    If WorksheetFunction.CountIf(Range("qПриложенияСхемыПротоколы[id]"), actData.id_act) > 5 And НАСТР_СоздатьРеестрПрилАОСР = "да" Then
        createReestrPril actData.row.row, actData.новаяПапка, actData.имяАкта, nReestr
        tScemas = "Реестр документов, подтверждающих соответствие работ предъявляемым к ним требованиям"
    Else
        tScemas = НайтиЗначение(actData.id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[Исп.схемы]")
        tProtocols = НайтиЗначение(actData.id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[Протоколы]")
    End If
    
    ' Добавление специфичных для АОСР данных
    'наим_пр_докум = actData.row.Cells(Range("т_База_актов[Проектная / рабочая документация]").column).value

    Dict.Add "Наим_пр_докум", НайтиЗначение(actData.id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[п2]")
    Dict.Add "выполнено_с", Combine_Values(";", True, (actData.row.Cells(Range("т_База_актов[Выполнено в соответствии с]").column).value), НайтиЗначение(actData.id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[п6]"))
    Dict.Add "Наименование_материалов", tMaterials
    Dict.Add "Исполнительные_схемы", Combine_Values("; ", True, tScemas, tProtocols)
    Dict.Add "Приложения", Replace(Combine_Values("; ", True, Сцепка_Приложений(tScemas, tProtocols, tMaterials_pril), actData.приложения_вручную), "; ", ";" & Chr(10))
    
    ' Добавление данных о людях
    Call AddPeopleData(Dict, actData)
End Sub

' =============================================================================
' ФУНКЦИИ ДЛЯ ОБРАБОТКИ МАТЕРИАЛОВ И ПРИЛОЖЕНИЙ
' =============================================================================

' Получение данных о материалах для АОСР
Private Function GetMaterialsData(id_act As String, tAVK As String) As String
    Dim tMaterials As String
    Dim tMaterials_pril As String
    
    If WorksheetFunction.CountIf(Range("qПриложенияМатериалы[id]"), id_act) > 5 And НАСТР_СоздатьРеестрМатАОСР = "да" Then
        tMaterials = "Реестр документов, подтверждающих качество и безопасность материалов"
    Else
        tMaterials = НайтиЗначение(id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[Мат_серт]")
        tMaterials = Combine_Values("; ", True, tAVK, tMaterials)
    End If
    
    GetMaterialsData = tMaterials
End Function

' Получение данных о схемах и протоколах для АОСР
Private Function GetSchemasAndProtocolsData(id_act As String) As String
    Dim tScemas As String
    Dim tProtocols As String
    
    If WorksheetFunction.CountIf(Range("qПриложенияСхемыПротоколы[id]"), id_act) > 5 And НАСТР_СоздатьРеестрПрилАОСР = "да" Then
        tScemas = "Реестр документов, подтверждающих соответствие работ предъявляемым к ним требованиям"
    Else
        tScemas = НайтиЗначение(id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[Исп.схемы]")
        tProtocols = НайтиЗначение(id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[Протоколы]")
    End If
    
    GetSchemasAndProtocolsData = Combine_Values("; ", True, tScemas, tProtocols)
End Function

' =============================================================================
' ФУНКЦИИ ДЛЯ СОЗДАНИЯ РЕЕСТРОВ
' =============================================================================

' Создание реестра материалов для АОСР
Private Sub CreateMaterialsRegistry(actData As actData, nReestr As String)
    If WorksheetFunction.CountIf(Range("qПриложенияМатериалы[id]"), actData.id_act) > 5 And НАСТР_СоздатьРеестрМатАОСР = "да" Then
        Call createReestrMaterials(actData.row.row, actData.новаяПапка, actData.имяАкта, nReestr)
    End If
End Sub

' Создание реестра приложений для АОСР
Private Sub CreateAttachmentsRegistry(actData As actData, nReestr As String)
    If WorksheetFunction.CountIf(Range("qПриложенияСхемыПротоколы[id]"), actData.id_act) > 5 And НАСТР_СоздатьРеестрПрилАОСР = "да" Then
        createReestrPril actData.row.row, actData.новаяПапка, actData.имяАкта, nReestr
    End If
End Sub

