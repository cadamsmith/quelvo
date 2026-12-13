<%@ Page Language="C#" MasterPageFile="~/Site.Master" AutoEventWireup="true" CodeBehind="List.aspx.cs" Inherits="LegacyWebForms.Web.Orders.List" %>
<%@ Register TagPrefix="uc" TagName="Totals" Src="~/Controls/Totals.ascx" %>
<%-- Synthetic fixture: a page with a partial postback and a data-source control.
     A control commented out on the server never runs and is not counted:
     <asp:ObjectDataSource ID="OldSource" runat="server" />
--%>
<asp:Content ContentPlaceHolderID="MainContent" runat="server">
    <asp:UpdatePanel ID="OrdersPanel" runat="server">
        <ContentTemplate>
            <asp:GridView ID="OrdersGrid" DataSourceID="OrdersSource" AllowPaging="true"
                EmptyDataText='<%# Resources.NoOrders %>' runat="server">
                <Columns>
                    <asp:BoundField DataField="Placed" HeaderText="Placed" />
                </Columns>
            </asp:GridView>
            <asp:Button ID="Refresh" runat="server" Text="Refresh" />
        </ContentTemplate>
    </asp:UpdatePanel>
    <asp:SqlDataSource ID="OrdersSource" runat="server"
        ConnectionString="<%$ ConnectionStrings:OrdersDb %>"
        SelectCommand="SELECT Id, Placed FROM Orders" />
    <uc:Totals ID="Totals" runat="server" />
</asp:Content>
