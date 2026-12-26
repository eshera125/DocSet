Attribute VB_Name = "CURSOR_RIBBON"
' Объявление переменных и API функций
Public objRib As IRibbonUI

#If VBA7 Then
    Public Declare PtrSafe Sub RtlMoveMemory Lib "kernel32" (ByRef Destination As Any, ByRef Source As Any, ByVal Length As LongPtr)
#Else
    Public Declare Sub RtlMoveMemory Lib "kernel32" (ByRef Destination As Any, ByRef Source As Any, ByVal Length As Long)
#End If

' Загрузка ленты
Sub RibbonOnLoad(ribbon As IRibbonUI)
    Set objRib = ribbon
    Call WriteRibbon(objRib)
End Sub

' Обновление состояния ленты
Sub RefreshRibbon()
    On Error GoTo Err_discr
     
    If objRib Is Nothing Then
        Call RestoreRibbon(objRib)
        If objRib Is Nothing Then GoTo Err_discr
    End If
     
    objRib.Invalidate
    Exit Sub
 
Err_discr:
    MsgBox "Ошибка при обращении к Ленте." & vbNewLine & "Сохраните и перезагрузите файл", vbCritical, "ошибки ленты"
End Sub

' Сохранение указателя на ленту
Sub WriteRibbon(objRibbon As Object)
    Dim pr As DocumentProperty
    Dim prs As DocumentProperties
    Dim bExist As Boolean
     
    Set prs = ThisWorkbook.CustomDocumentProperties
    bExist = False
     
    For Each pr In prs
        If pr.Name = "RibbonPointer" Then
            bExist = True
            Exit For
        End If
    Next
     
    If Not bExist Then
        prs.Add Name:="RibbonPointer", LinkToContent:=False, Type:=msoPropertyTypeString, value:=ObjPtr(objRibbon)
    Else
       ThisWorkbook.CustomDocumentProperties("RibbonPointer").value = ObjPtr(objRibbon)
    End If
End Sub

' Восстановление указателя на ленту
Sub RestoreRibbon(objRibbon As Object)
    Dim llPointer As LongPtr
    
    'Чтение указателя из пользовательского свойства
    llPointer = CLngPtr(ThisWorkbook.CustomDocumentProperties("RibbonPointer"))
    
    'Восстановление объекта через API
    Call RtlMoveMemory(objRibbon, llPointer, LenB(llPointer))
End Sub
Private Sub ПерезагрузитьЛенту(control As IRibbonControl)
    Call RefreshRibbon
End Sub
Private Sub GenerateError()
    Dim r As Long
    r = 1 / 0 'Генерация ошибки делением на ноль
End Sub
