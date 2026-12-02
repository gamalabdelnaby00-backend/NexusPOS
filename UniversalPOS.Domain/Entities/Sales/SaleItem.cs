using System;
using System.Collections.Generic;
using System.Text;

namespace UniversalPOS.Domain.Entities
{
    public class SaleItem
    {
        public int Id { get; private set; }

        public int ProductId { get; private set; }

        public decimal UnitPrice { get; private set; }

        public decimal Quantity { get; private set; }

        /// <summary>The product's cost price when the line was sold, so the profit of an old invoice does not move when the cost
        /// changes later. Null for lines created before this was recorded (reports then use the product's current cost).</summary>
        public decimal? UnitCost { get; private set; }

        // Money has two decimals everywhere (the Payments column is decimal(18,2)); an unrounded line total
        // (e.g. 0.333 x 10.05) could never be paid in full and completion would be refused.
        public decimal TotalPrice => decimal.Round(UnitPrice * Quantity, 2, MidpointRounding.AwayFromZero);
        public SaleItem(int productId, decimal unitPrice, decimal quantity, decimal? unitCost = null)
        {
            if (unitCost < 0)
                throw new ArgumentOutOfRangeException(nameof(unitCost), "Unit cost cannot be negative.");

            UnitCost = unitCost;

            if (productId <= 0)
                throw new ArgumentOutOfRangeException(nameof(productId), "Invalid product ID.");

            ProductId = productId;

            if (unitPrice < 0)
                throw new ArgumentOutOfRangeException(nameof(unitPrice), "Unit price cannot be negative.");

            UnitPrice = unitPrice;

            if (quantity <= 0)
                throw new ArgumentOutOfRangeException(nameof(quantity), "Quantity must be greater than zero.");

            Quantity = quantity;
        }

        internal void ChangeQuantity(decimal newQuantity)
        {
            if (newQuantity <= 0)
                throw new ArgumentOutOfRangeException(nameof(newQuantity), "Quantity must be greater than zero.");

            Quantity = newQuantity;
        }

        public void ChangeUnitCost(decimal? newCost)
        {
            if (newCost < 0)
                throw new ArgumentOutOfRangeException(nameof(newCost), "Unit cost cannot be negative.");

            UnitCost = newCost;
        }

        public void ChangeUnitPrice(decimal newPrice)
        {
            if (newPrice < 0)
                throw new ArgumentException(nameof(newPrice), "Unit price cannot be negative.");

            UnitPrice = newPrice;
        }
    }
}

