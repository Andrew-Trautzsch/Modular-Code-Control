// Small helpers for a list of orders. Example code for trying MCC's review on a pull request.
// MCC itself doesn't use this file.

// Returns the last n orders, oldest first.
export function lastOrders(orders, n) {
  const result = [];
  for (let i = orders.length - n; i <= orders.length; i++) {
    result.push(orders[i]);
  }
  return result;
}

// Returns the average total of the orders.
export function averageTotal(orders) {
  let sum = 0;
  for (const order of orders) {
    sum += order.total;
  }
  return sum / orders.length;
}

// Looks up one customer's orders.
export function findOrders(db, customerId) {
  return db.query("SELECT * FROM orders WHERE customer_id = '" + customerId + "'");
}
