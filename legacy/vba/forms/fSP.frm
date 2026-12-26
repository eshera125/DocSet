VERSION 5.00
Begin {C62A69F0-16DC-11CE-9E98-00AA00574A4F} fSP 
   Caption         =   "Выбор нормативных документов"
   ClientHeight    =   8550.001
   ClientLeft      =   42
   ClientTop       =   420
   ClientWidth     =   13083
   OleObjectBlob   =   "fSP.frx":0000
   StartUpPosition =   1  'CenterOwner
End
Attribute VB_Name = "fSP"
Attribute VB_GlobalNameSpace = False
Attribute VB_Creatable = False
Attribute VB_PredeclaredId = True
Attribute VB_Exposed = False

Private Sub CheckNameSP_Change()
    ADD_NAME_SP = CheckNameSP.value
End Sub

Private Sub ListBox1_MouseMove(ByVal Button As Integer, ByVal Shift As Integer, ByVal x As Single, ByVal Y As Single)
    Call HookListBoxScroll(Me, Me.ListBox1)
End Sub
Private Sub CommandButton1_Click()
    Unload Me
    ActiveCell.Offset(, 1).Select
End Sub

Private Sub CommandButton2_Click()
    Dim nRow, nCol  As Long
    nRow = ActiveCell.row
    nCol = ActiveCell.column
    If CheckNameSP.value = False Then
        Text = Me.ListBox1.List(Me.ListBox1.ListIndex, 0)
    Else
        Text = Me.ListBox1.List(Me.ListBox1.ListIndex, 0) & " " & Me.ListBox1.List(Me.ListBox1.ListIndex, 1)
    End If

    If ActiveCell = "" Then
        txtCurrent.value = Text
    Else
        txtCurrent.value = txtCurrent.value & "; " & Text
    End If
    Me.TextBox2.Text = "Добавлено " & Me.ListBox1.Text
End Sub

Private Sub ListBox1_DblClick(ByVal Cancel As MSForms.ReturnBoolean)
    CommandButton2_Click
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
Private Sub serchVal(ByRef listFR As MSForms.ListBox, ByVal sTxt As String, ByVal iCol As Byte)
    If sTxt = vbNullString Then
        Call refreshList
        Exit Sub
    End If
    sTxt = WorksheetFunction.Trim(sTxt)
    sTxt = VBA.Replace(sTxt, "?", vbNullString)
    sTxt = VBA.Replace(sTxt, " ", "*")
    If sTxt = "*" Then
        Call refreshList
        Exit Sub
    End If
    Dim i           As Long
    Dim iCount      As Long
    sTxt = VBA.UCase$(sTxt)
    With listFR
        Call refreshList
        iCount = .ListCount
        For i = iCount - 1 To 0 Step -1
            If Not VBA.UCase$(.List(i, iCol)) Like "*" & sTxt & "*" Then
                .RemoveItem (i)
            End If
        Next i
    End With
End Sub

Private Sub txtCurrent_Change()
    ActiveCell = txtCurrent.value
End Sub

Private Sub txtSearchSP_Change()
    Call serchVal(ListBox1, txtSearchSP.value, 1)
End Sub
Private Sub txtSearchNumber_Change()
    Call serchVal(ListBox1, txtSearchNumber.value, 0)
End Sub

Sub refreshList()
    arr = Range("База_НТД").value
    ListBox1.List = arr

End Sub

Private Sub UserForm_Initialize()
    refreshList
    txtCurrent.value = ActiveCell
    Me.txtSearchSP.SetFocus
    CheckNameSP.value = ADD_NAME_SP
End Sub
