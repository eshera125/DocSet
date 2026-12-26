VERSION 5.00
Begin {C62A69F0-16DC-11CE-9E98-00AA00574A4F} fActs 
   Caption         =   "Выбор актов для сборки в АООК"
   ClientHeight    =   7820
   ClientLeft      =   42
   ClientTop       =   420
   ClientWidth     =   14973
   OleObjectBlob   =   "fActs.frx":0000
   StartUpPosition =   1  'CenterOwner
End
Attribute VB_Name = "fActs"
Attribute VB_GlobalNameSpace = False
Attribute VB_Creatable = False
Attribute VB_PredeclaredId = True
Attribute VB_Exposed = False



Private Sub CommandButton1_Click()
    Unload Me
    ActiveCell.Offset(, 1).Select
End Sub

Private Sub CommandButton2_Click()
    Dim s      As String
    If Me.ListBox1.List(Me.ListBox1.ListIndex, 2) <> "АООК" Then
        s = Me.ListBox1.List(Me.ListBox1.ListIndex, 0)
        If ActiveCell = "" Then
            TextBox1.value = s
        Else
            TextBox1.value = TextBox1.value & ", " & s
        End If
        'Me.Label1.Caption = "Добавлены акты: " & ActiveCell
    Else
        Call MsgBox("Привязать акт АООК невозможно.", vbOKOnly, "Неверный тип акта")
    End If

End Sub


Private Sub Label2_Click()

End Sub

Private Sub ListBox1_Change()
    Me.Label2.Caption = Me.ListBox1.List(Me.ListBox1.ListIndex, 12)
    Me.Label3.Caption = Me.ListBox1.List(Me.ListBox1.ListIndex, 17)
    Me.Label7.Caption = Me.ListBox1.List(Me.ListBox1.ListIndex, 2)
    'Me.Label4.Caption = Me.ListBox1.List(Me.ListBox1.ListIndex, 12)
End Sub

Private Sub ListBox1_DblClick(ByVal Cancel As MSForms.ReturnBoolean)
    CommandButton2_Click
End Sub


Private Sub TextBox1_Change()
    ActiveCell = TextBox1.value
End Sub

Private Sub UserForm_Initialize()
    arr = Range("т_База_актов[[id]:[Дата акта]]").value
    ListBox1.List = arr
    With Me.ListBox1
        For i = 0 To .ListCount - 1
            .List(i, 21) = Format(.List(i, 21), "DD.MM.YYYY")
        Next
    End With
    TextBox1.value = ActiveCell
End Sub
