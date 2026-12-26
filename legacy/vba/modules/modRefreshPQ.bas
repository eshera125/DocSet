Attribute VB_Name = "modRefreshPQ"
Option Explicit
'Option Private Module
Public Sub ОбновитьМатериалы()
    Dim cn As Object
    ThisWorkbook.Queries.FastCombine = True
    For Each cn In ThisWorkbook.Connections
        If cn = "Запрос — qВсеДанныеВАкт" _
        Or cn = "Запрос — qПриложенияСхемыПротоколы" _
        Or cn = "Запрос — qПриложенияМатериалы" _
        Then cn.Refresh
    Next cn
End Sub
Public Sub ОбновитьАООК()
    Dim cn As Object
    ThisWorkbook.Queries.FastCombine = True
    For Each cn In ThisWorkbook.Connections
        If cn = "Запрос — qАООК" Then cn.Refresh
    Next cn
End Sub
Public Sub ОбновитьРеестрПоАктам()
    Dim cn As Object
    ThisWorkbook.Queries.FastCombine = True
    For Each cn In ThisWorkbook.Connections
        If cn = "Запрос — qРеестрПоАктам" Then cn.Refresh
    Next cn
End Sub


Public Sub ОбновитьРеестрПоТипам()
    Dim cn As Object
    ThisWorkbook.Queries.FastCombine = True
    For Each cn In ThisWorkbook.Connections
        If cn = "Запрос — qРеестрПоТипам" Then cn.Refresh
    Next cn
End Sub


Public Sub ОбновитьВспомогательныеТаблицы()
    Dim cn As Object
    ThisWorkbook.Queries.FastCombine = True
    For Each cn In ThisWorkbook.Connections
        If cn = "Запрос — выбор_т_Материалы" _
        Or cn = "Запрос — выбор_т_Материалы_Подкатегория" _
        Or cn = "Запрос — выбор_т_Материалы_Категория" _
        Then cn.Refresh
    Next cn
End Sub

Public Sub ОбновитАВК()
    Dim cn As Object
    ThisWorkbook.Queries.FastCombine = True
    For Each cn In ThisWorkbook.Connections
        If cn = "Запрос — т_АВК" _
        Or cn = "Запрос — т_общие_данные_АВК" _
        Then cn.Refresh
    Next cn
End Sub
Sub show()
    fSP.show
End Sub

Public Sub ОбновитьЖВЗП()
    Dim cn As Object
    ThisWorkbook.Queries.FastCombine = True
    For Each cn In ThisWorkbook.Connections
        If cn = "Запрос — т_ЖВЗП" Then cn.Refresh
    Next cn
End Sub

Sub ОбновитьЖВК()
    Dim cn As Object
    ThisWorkbook.Queries.FastCombine = True
    For Each cn In ThisWorkbook.Connections
        If cn = "Запрос — т_ЖВК" Then cn.Refresh
    Next cn
End Sub

