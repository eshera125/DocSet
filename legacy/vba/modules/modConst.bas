Attribute VB_Name = "modConst"
Option Explicit
Option Private Module

Public Const SH_ACTS As String = "База актов"
Public Const SH_MATERIALS As String = "Материалы"
Public Const TB_MATERIALS As String = "т_Материалы"
Public Const NO_CATEGORY As String = "<Без категории>"

Public Const SH_REFERENCES As String = "Справочники"
'Public Const TB_TEMP As String = "TB_TEMP"
Public Const TB_TEMP As String = "Таблица_выбор_т_Материалы"
'Public Const TB_CATEGORY As String = "TB_CATEGORY"
Public Const TB_CATEGORY As String = "Таблица_выбор_т_Материалы_Категория"
'Public Const TB_MATERIALS_TEMP As String = "TB_MATERIALS"
Public Const TB_MATERIALS_TEMP As String = "Таблица_выбор_т_Материалы_Подкатегория"
Public ADD_NAME_SP  As Boolean
Public STANDART_ACT_NAMES As Variant

Public НАСТР_СоздатьРеестрМатАОСР As String    '
Public НАСТР_СоздатьРеестрПрилАОСР As String    '
Public НАСТР_Создать_ПДФ As String    '
Public НАСТР_АВК_в_АОСР As String    '
Public НАСТР_названия_мат_прил As String    '
Public НАСТР_АООК_указ_материалы As String    '
Public НАСТР_удал_АН As String    '
Public НАСТР_удал_Подр As String    '
Public НАСТР_удал_Иное As String    '
Public НАСТР_удал_ГП As String    '
Public НАСТР_удал_СКГП As String    '
Public НАСТР_блокировка_Актов As String    '
Public НАСТР_блокировка_Материалов As String    '
Public НАСТР_мат_АООК As String    '


Sub Load_STANDART_ACT_NAMES()
    STANDART_ACT_NAMES = Array("АОСР", "АООК", "АОСР_старый", "АООК_старый", "АОГРОКС", "АРООКС", "АОУСИТО")
End Sub
Sub ReadOptions()
On Error Resume Next
    НАСТР_СоздатьРеестрМатАОСР = Range("СоздатьРеестрМатАОСР").value
    НАСТР_СоздатьРеестрПрилАОСР = Range("СоздатьРеестрПрилАОСР").value
    НАСТР_Создать_ПДФ = Range("НАСТР_Создать_ПДФ").value
    НАСТР_АВК_в_АОСР = Range("НАСТР_АВК_в_АОСР").value
    НАСТР_названия_мат_прил = Range("НАСТР_названия_мат_прил").value
    НАСТР_АООК_указ_материалы = Range("АООК_перечислитьМатериалы").value
    НАСТР_удал_ГП = Range("НАСТР_удал_ГП").value
    НАСТР_удал_СКГП = Range("НАСТР_удал_СКГП").value
    НАСТР_удал_АН = Range("НАСТР_удал_АН").value
    НАСТР_удал_Подр = Range("НАСТР_удал_Подр").value
    НАСТР_удал_Иное = Range("НАСТР_удал_Иное").value
    НАСТР_блокировка_Актов = Range("НАСТР_блокировка_Актов").value
    НАСТР_блокировка_Материалов = Range("НАСТР_блокировка_Материалов").value
    НАСТР_мат_АООК = Range("НАСТР_мат_АООК").value
End Sub

Sub ПроверитьВерсиюExcel()
    Dim ТекущаяВерсия As Integer
    Dim ТекущаяСборка As Long

    ТекущаяВерсия = CInt(Split(Application.Version, ".")(0))
    ТекущаяСборка = CLng(Application.Build)

    If ТекущаяВерсия < 16 Then
        MsgBox "Ваша версия Excel (" & Application.Version & ") устарела. Обновите Excel до версии 2016 (сборка 5278) или более новой для корректной работы.", vbInformation, "Устаревшая версия Excel"
    ElseIf ТекущаяСборка < 5278 Then
        MsgBox "Ваша сборка Excel (" & Application.Version & "." & ТекущаяСборка & ") устарела. Обновите Excel для корректной работы.", vbInformation, "Устаревшая сборка Excel"
    End If
End Sub

