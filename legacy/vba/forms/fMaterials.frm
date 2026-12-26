VERSION 5.00
Begin {C62A69F0-16DC-11CE-9E98-00AA00574A4F} fMaterials 
   Caption         =   "Выбор материалов"
   ClientHeight    =   8860.001
   ClientLeft      =   77
   ClientTop       =   203
   ClientWidth     =   15302
   OleObjectBlob   =   "fMaterials.frx":0000
   StartUpPosition =   1  'CenterOwner
End
Attribute VB_Name = "fMaterials"
Attribute VB_GlobalNameSpace = False
Attribute VB_Creatable = False
Attribute VB_PredeclaredId = True
Attribute VB_Exposed = False
Option Explicit

Private Sub btnOk_Click()
    Dim indexVal As Integer
    With ThisWorkbook.Worksheets(modConst.SH_ACTS)

        indexVal = listSubTwo.ListIndex
        If indexVal = -1 Then
            Call MsgBox("Выберите строку с материалом.", vbExclamation, "Ничего не выбрано")
            Exit Sub
        End If

        Dim lRow As Long
        lRow = ActiveCell.row
        Dim sVal As String
        Dim sValNew As String
        sVal = .Cells(lRow, ActiveCell.column).Value2
        sValNew = "[" & listSubTwo.List(indexVal, 0) & "]_" & listSubTwo.List(indexVal, 1) & ";"
        If sVal = vbNullString Then
            sVal = sValNew
        Else
            sVal = sVal & vbNewLine & sValNew
        End If

        '.Cells(lRow, ActiveCell.Column).Value2 = sVal
        Me.TextBox1.value = sVal
    End With

End Sub


Private Sub listMain_Click()
    Call loadArrFromTabelSubOn
End Sub

Private Sub loadArrFromTabelMain()
    Dim arr    As Variant
    arr = getValFromTabelMaterials(modConst.SH_REFERENCES, modConst.TB_CATEGORY)
    If IsArray(arr) Then listMain.List = arr
End Sub

Private Sub listSubOne_Click()
    Dim indexVal As Integer
    Dim arr    As Variant
    indexVal = listSubOne.ListIndex
    If indexVal = -1 Then Exit Sub
    With listSubTwo
        .Clear
        arr = filterTabelByFild(listSubOne.List(indexVal, 0), listSubOne.List(indexVal, 2))
        If IsArray(arr) Then .List = arr
    End With
End Sub

Private Sub loadArrFromTabelSubOn()
    Dim indexVal As Integer
    Dim arr    As Variant
    indexVal = listMain.ListIndex
    If indexVal = -1 Then Exit Sub
    With listSubOne
        .Clear
        listSubTwo.Clear
        arr = getValFromTabelMaterials(modConst.SH_REFERENCES, modConst.TB_MATERIALS_TEMP)
        Dim i  As Long
        Dim j  As Long
        Dim iCount As Long
        iCount = UBound(arr, 1)
        Dim sVal As String
        Dim iVal As Long
        sVal = listMain.List(indexVal, 0)
        iVal = VBA.CInt(listMain.List(indexVal, 1))
        If iVal = 0 Then Exit Sub
        ReDim newArr(1 To iVal, 1 To 3) As String
        For i = 1 To iCount
            If arr(i, 3) = sVal Then
                j = j + 1
                newArr(j, 1) = arr(i, 1)
                newArr(j, 2) = arr(i, 2)
                newArr(j, 3) = arr(i, 3)
            End If
        Next i
        If j > 0 Then .List = newArr
    End With
End Sub


Private Sub listSubTwo_DblClick(ByVal Cancel As MSForms.ReturnBoolean)
    btnOk_Click
End Sub

Private Sub TextBox1_Change()
    ActiveCell = Me.TextBox1.value
End Sub
Private Sub UserForm_Initialize()
    ' Устанавливаем позицию формы
    Me.StartUpPosition = 0
    Me.Left = Application.Left + (0.5 * Application.Width) - (0.5 * Me.Width)
    Me.Top = Application.Top + (0.5 * Application.Height) - (0.5 * Me.Height)

    ' Устанавливаем значение TextBox1
    Me.TextBox1.value = ActiveCell.value

    ' Загружаем данные в listMain
    Call loadArrFromTabelMain
End Sub
Private Sub btnCancel_Click()
    Unload Me
End Sub
Private Sub btnMain_Click()
    With btnMain
        If .Caption = "p" Then
            .Caption = "q"
            Call filterTabelByCol(modConst.SH_REFERENCES, modConst.TB_CATEGORY, "Категория", 2)
        Else
            .Caption = "p"
            Call filterTabelByCol(modConst.SH_REFERENCES, modConst.TB_CATEGORY, "Категория", 1)
        End If
    End With
    Call loadArrFromTabelMain
End Sub
Private Sub btnSubOne_Click()
    Dim indexVal As Integer
    indexVal = listMain.ListIndex
    If indexVal = -1 Then Exit Sub
    With btnSubOne
        If .Caption = "p" Then
            .Caption = "q"
            Call filterTabelByCol(modConst.SH_REFERENCES, modConst.TB_MATERIALS_TEMP, "Название материала", 2)
        Else
            .Caption = "p"
            Call filterTabelByCol(modConst.SH_REFERENCES, modConst.TB_MATERIALS_TEMP, "Название материала", 1)
        End If
    End With
    Call loadArrFromTabelSubOn
End Sub
Private Sub txtSerchMainList_Change()
    Call serchVal(listMain, txtSerchMainList.value, 0, True)
End Sub
Private Sub txtSerchSubOne_Change()
    Call serchVal(listSubOne, txtSerchSubOne.value, 0, False)
End Sub

'* * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * *
'* Sub        : serchVal
'* Created    : 21-08-2022 13:24
'* Author     : VBATools
'* Contacts   : http://vbatools.ru/ https://vk.com/vbatools
'* Copyright  : VBATools.ru
'* Argument(s):                     Description
'*
'* ByRef listFR As MSForms.ListBox :
'* ByVal sTxt As String            :
'* ByVal iCol As Byte              :
'* ByVal bList As Boolean          : true -> listMain; false -> listSubOne
'*
'* * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * *
Private Sub serchVal(ByRef listFR As MSForms.ListBox, ByVal sTxt As String, ByVal iCol As Byte, ByVal bList As Boolean)
    If sTxt = vbNullString Then
        Call refreshList(bList)
        Exit Sub
    End If
    sTxt = WorksheetFunction.Trim(sTxt)
    sTxt = VBA.Replace(sTxt, "?", vbNullString)
    sTxt = VBA.Replace(sTxt, " ", "*")
    If sTxt = "*" Then
        Call refreshList(bList)
        Exit Sub
    End If
    Dim i      As Long
    Dim iCount      As Long
    sTxt = VBA.UCase$(sTxt)
    With listFR
        Call refreshList(bList)
        iCount = .ListCount
        For i = iCount - 1 To 0 Step -1
            If Not VBA.UCase$(.List(i, iCol)) Like "*" & sTxt & "*" Then
                .RemoveItem (i)
            End If
        Next i
    End With
End Sub

Private Sub refreshList(ByVal bList As Boolean)
    If bList Then
        Call loadArrFromTabelMain
    Else
        Call loadArrFromTabelSubOn
    End If
End Sub

Private Sub UserForm_QueryClose(Cancel As Integer, CloseMode As Integer)
    ActiveCell.Offset(, 1).Select
End Sub

