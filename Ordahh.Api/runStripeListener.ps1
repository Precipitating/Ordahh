$events = "checkout.session.completed,checkout.session.expired,refund.created,refund.updated"
stripe listen --events $events --forward-to http://localhost:5276/api/payments/webhook