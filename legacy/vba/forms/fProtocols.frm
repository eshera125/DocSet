VERSION 5.00
Begin {C62A69F0-16DC-11CE-9E98-00AA00574A4F} fProtocols 
   Caption         =   "Выбор результатов испытаний"
   ClientHeight    =   7095
   ClientLeft      =   42
   ClientTop       =   420
   ClientWidth     =   14735
   OleObjectBlob   =   "fProtocols.frx":0000
   StartUpPosition =   1  'CenterOwner
End
Attribute VB_Name = "fProtocols"
Attribute VB_GlobalNameSpace = False
Attribute VB_Creatable = False
Attribute VB_PredeclaredId = True
Attribute VB_Exposed = False



Private Sub CommandButton1_Click()
    Unload Me
    ActiveCell.Offset(, 1).Select
End Sub

Private Sub CommandButton2_Click()
    Dim s           As String
    s = "[" & Me.ListBox1.List(Me.ListBox1.ListIndex, 0) & "] " & Me.ListBox1.List(Me.ListBox1.ListIndex, 1) & _
            " " & Me.ListBox1.List(Me.ListBox1.ListIndex, 3) & _
            " " & Me.ListBox1.List(Me.ListBox1.ListIndex, 4)
    If ActiveCell = "" Then
        TextBox1.value = s
    Else
        TextBox1.value = TextBox1.value & ";" & Chr(10) & s
    End If
    'Me.Label1.Caption = "Добавлено " & s
End Sub

Private Sub ListBox1_DblClick(ByVal Cancel As MSForms.ReturnBoolean)
    CommandButton2_Click
End Sub



Private Sub TextBox1_Change()
    ActiveCell = TextBox1.value
End Sub

Private Sub UserForm_Initialize()
    arr = Range("т_Протоколы").value
    ListBox1.List = arr
    TextBox1.value = ActiveCell
End Sub
