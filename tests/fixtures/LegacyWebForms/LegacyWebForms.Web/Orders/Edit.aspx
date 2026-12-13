<%@ Page Language="C#" MasterPageFile="~/Site.Master" AutoEventWireup="true" CodeBehind="Edit.aspx.cs" Inherits="LegacyWebForms.Web.Orders.Edit" %>
<asp:Content ContentPlaceHolderID="MainContent" runat="server">
    <asp:TextBox ID="Reference" runat="server" ReadOnly="true" />
    <asp:textbox ID="Notes" runat="server" />
    <!-- An HTML comment does not stop a server control: this one still runs. -->
    <!-- <asp:Label ID="Hint" runat="server" /> -->
    <asp:Button ID="Save" runat="server" Text="Save" OnClick="Save_Click" />
</asp:Content>
