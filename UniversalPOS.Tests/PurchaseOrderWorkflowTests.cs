using System;
using System.Collections.Generic;
using System.Linq;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Domain.Entities;
using UniversalPOS.Domain.Enums;
using Xunit;

namespace UniversalPOS.Tests;

public class PurchaseOrderWorkflowTests
{
    private static readonly DateTime Now = new(2026, 11, 5, 9, 0, 0, DateTimeKind.Utc);

    private static Purchase NewOrder(params PurchaseItem[] items)
    {
        var order = Purchase.CreateOrder(supplierId: 1, branchId: 1, createdByUserId: 7, orderNumber: "PO-2026-000001", createdAtUtc: Now);
        foreach (var item in items) order.AddItem(item);
        return order;
    }

    private static PurchaseItem Box(int productId = 1, decimal quantity = 2m, decimal unitCost = 90m) =>
        new(productId, "P" + productId, "Product " + productId, "Box", "علبة", "Box", 30m, unitCost, quantity);

    [Fact]
    public void A_new_order_waits_for_approval_and_records_who_created_it()
    {
        var order = NewOrder(Box());

        Assert.Equal(PurchaseStatus.PendingApproval, order.Status);
        Assert.Equal(7, order.CreatedByUserId);
        Assert.Equal(1, order.BranchId);
        Assert.Equal(Now, order.CreatedAtUtc);
        Assert.Null(order.ApprovedByUserId);
    }

    [Fact]
    public void Line_total_is_quantity_times_the_frozen_unit_price_and_stock_quantity_uses_the_conversion()
    {
        var item = Box(quantity: 3m, unitCost: 90m);

        Assert.Equal(270m, item.LineTotal);
        Assert.Equal(90m, item.BaseQuantity);          // 3 boxes x 30 base units
    }

    [Fact]
    public void Changing_the_quantity_recalculates_the_total_but_never_the_price()
    {
        var order = NewOrder(Box(quantity: 2m, unitCost: 90m));
        var item = order.Items.Single();

        order.ChangeItemQuantity(item, 5m, userId: 9, Now.AddMinutes(5));

        Assert.Equal(90m, item.UnitCost);
        Assert.Equal(450m, order.TotalAmount);
        Assert.Equal(9, order.LastModifiedByUserId);
    }

    [Fact]
    public void Approval_records_who_and_when_and_does_not_receive_the_goods()
    {
        var order = NewOrder(Box());

        order.Approve(userId: 3, Now.AddHours(1));

        Assert.Equal(PurchaseStatus.Approved, order.Status);
        Assert.Equal(3, order.ApprovedByUserId);
        Assert.Equal(Now.AddHours(1), order.ApprovedAtUtc);
        Assert.Null(order.ReceivedAtUtc);
    }

    [Fact]
    public void An_order_without_items_cannot_be_approved()
    {
        var order = NewOrder();
        Assert.Throws<InvalidOperationException>(() => order.Approve(3, Now));
    }

    [Fact]
    public void An_approved_order_can_no_longer_be_edited_approved_again_or_rejected()
    {
        var order = NewOrder(Box());
        order.Approve(3, Now);

        Assert.Throws<InvalidOperationException>(() => order.Approve(3, Now));
        Assert.Throws<InvalidOperationException>(() => order.Reject(3, "no", Now));
        Assert.Throws<InvalidOperationException>(() => order.ChangeItemQuantity(order.Items.Single(), 9m, 3, Now));
        Assert.Throws<InvalidOperationException>(() => order.RemoveItem(order.Items.Single(), 3, Now));
    }

    [Fact]
    public void Rejection_keeps_the_reason_and_the_responsible_user()
    {
        var order = NewOrder(Box());

        order.Reject(userId: 4, "  price too high  ", Now);

        Assert.Equal(PurchaseStatus.Rejected, order.Status);
        Assert.Equal(4, order.RejectedByUserId);
        Assert.Equal("price too high", order.RejectionReason);
    }

    [Fact]
    public void Only_an_approved_order_can_be_received()
    {
        var pending = NewOrder(Box());
        Assert.Throws<InvalidOperationException>(() => pending.MarkReceived(5, Now));

        pending.Approve(3, Now);
        pending.MarkReceived(5, Now.AddDays(1));

        Assert.Equal(PurchaseStatus.Received, pending.Status);
        Assert.Equal(5, pending.ReceivedByUserId);
    }

    [Fact]
    public void The_same_product_and_unit_cannot_be_added_twice()
    {
        var order = NewOrder(Box(productId: 1));
        Assert.Throws<InvalidOperationException>(() => order.AddItem(Box(productId: 1)));
    }

    // ------------------------------------------------------------------ units and prices

    private static PurchaseProductData Product(decimal baseCost, params ProductUnit[] units) =>
        new(1, "P1", "Panadol", "6221", "Pain", null, null, UnitOfMeasure.Piece, baseCost, true, units);

    [Fact]
    public void A_product_without_defined_units_is_bought_in_its_base_unit_at_its_cost()
    {
        var options = PurchaseUnitResolver.Build(Product(3m));

        var only = Assert.Single(options);
        Assert.Equal(1m, only.Factor);
        Assert.Equal(3m, only.UnitCost);
    }

    [Fact]
    public void A_bigger_unit_costs_the_base_cost_times_its_factor()
    {
        var strip = new ProductUnit(1, "Strip", "شريط", "Strip", 10m);
        var box = new ProductUnit(1, "Box", "علبة", "Box", 30m);

        var options = PurchaseUnitResolver.Build(Product(3m, strip, box));

        Assert.Equal(new[] { "Strip", "Box" }, options.Select(o => o.Code).ToArray());
        Assert.Equal(30m, options.Single(o => o.Code == "Strip").UnitCost);
        Assert.Equal(90m, options.Single(o => o.Code == "Box").UnitCost);
        Assert.Equal("Box", PurchaseUnitResolver.DefaultUnitCode(options));
    }

    [Fact]
    public void A_unit_that_is_not_allowed_for_purchase_is_not_offered()
    {
        var box = new ProductUnit(1, "Box", "علبة", "Box", 30m);
        var stripSaleOnly = new ProductUnit(1, "Strip", "شريط", "Strip", 10m, allowPurchase: false);

        var options = PurchaseUnitResolver.Build(Product(3m, box, stripSaleOnly));

        Assert.Equal("Box", Assert.Single(options).Code);
    }

    [Fact]
    public void An_inactive_unit_is_not_offered()
    {
        var box = new ProductUnit(1, "Box", "علبة", "Box", 30m);
        var strip = new ProductUnit(1, "Strip", "شريط", "Strip", 10m);
        strip.Deactivate();

        var options = PurchaseUnitResolver.Build(Product(3m, box, strip));

        Assert.Equal("Box", Assert.Single(options).Code);
    }

    [Fact]
    public void Unit_prices_are_rounded_to_two_decimals()
    {
        var unit = new ProductUnit(1, "Box", "علبة", "Box", 12m);

        var options = PurchaseUnitResolver.Build(Product(0.3333m, unit));

        Assert.Equal(4.00m, options.Single().UnitCost);
    }
}
