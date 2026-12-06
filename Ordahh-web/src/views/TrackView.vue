<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue'
import { useRoute } from 'vue-router'
import * as signalR from '@microsoft/signalr'
import { API_URL } from '../api'

const route = useRoute()
const code = route.params.code

const order = ref(null)
const loading = ref(true)
const error = ref('')


const steps = [
      { status: 'Received', label: 'Received' },
      { status: 'Preparing', label: 'Preparing' },
      { status: 'Completed', label: 'Ready' },
];

const statusLabels = {
    PendingPayment: 'Waiting for payment',
    Received: "We've got your order",
    Preparing: 'Being prepared',
    Completed: 'Ready!',
    Cancelled: 'This order was cancelled',
}

const currentStep = computed(() =>
      steps.findIndex(s => s.status === order.value?.status)
)

const connection = new signalR.HubConnectionBuilder()
      .withUrl(`${API_URL}/hubs/tracking`)
      .withAutomaticReconnect()
      .build()

async function loadOrder() {
      try {
        const response = await fetch(`${API_URL}/api/orders/track/${code}`)

        if (response.status === 404) {
          error.value = "We couldn't find that order. Check the link and try again."
          return
        }
        if (!response.ok) throw new Error(`Server returned ${response.status}`)

        order.value = await response.json()
        error.value = ''
      } catch (e) {
        error.value = 'Could not reach the server. Please try again.'
        console.error(e)
      } finally {
        loading.value = false
      }
}

function joinGroup() {
      return connection.invoke('JoinOrder', code)
}

onMounted(async () => {
      // a pushed update replaces the whole order
      connection.on('OrderStatusChanged', (updated) => {
        order.value = updated
      })

      // after a reconnect the server has forgotten our group, so rejoin and catch up
      connection.onreconnected(async () => {
        await joinGroup()
        await loadOrder()
      })

      // join the group BEFORE the first fetch, so no change can slip between the two
      try {
        await connection.start()
        await joinGroup()
      } catch (e) {
        console.error('Live updates unavailable', e)
      }

      await loadOrder()
})

onUnmounted(() => {
      connection.stop()
})
</script>

<template>
    <main>
        <h1>Your order</h1>

        <p v-if="loading">Loading...</p>
        <p v-else-if="error" class="error">{{ error }}</p>

        <section v-else-if="order" class="order" :class="`status-${order.status}`">
            <p class="status-text">{{ statusLabels[order.status] ?? order.status }}</p>
            <p class="where">{{ order.orderType === 'DineIn' ? `Table ${order.tableLabel}` : 'Takeaway' }}</p>

            <ol v-if="order.status !== 'Cancelled' && order.status !== 'PendingPayment'" class="steps">
                <li v-for="(step, index) in steps"
                    :key="step.status"
                    :class="{ done: index <= currentStep, current: index === currentStep }">
                    {{ step.label }}
                </li>
            </ol>

            <div v-if="order.status === 'PendingPayment'" class="payment-box">
                <p>Waiting for payment. If you've just paid, this updates in a moment.</p>
                <p v-if="order.paymentExpiresAt" class="muted">
                    Pay before {{ new Date(order.paymentExpiresAt).toLocaleTimeString() }}, or the order is released.
                </p>
                <a v-if="order.paymentUrl" :href="order.paymentUrl" class="pay-link">Pay now</a>
            </div>

            <div v-if="order.refundState" class="refund-box" :class="{ refunded: order.refundState === 'Refunded' }">
                <p class="refund-title">{{ order.refundState }}</p>

                <p v-if="order.refundState === 'Refunded' && order.refundedAt" class="muted">
                    Refunded on {{ new Date(order.refundedAt).toLocaleString()}}. <br/>
                    Your bank may take a few days to show it.
                </p>
                <p v-else class="muted">
                    Your payment is being returned to your original payment method.
                </p>
            </div>

            <p class="placed">Placed {{ new Date(order.createdAt).toLocaleString() }}</p>

            <ul class="lines">
                <li v-for="line in order.items" :key="line.menuItemId">
                    {{ line.quantity }}x {{ line.name }}
                </li>
            </ul>

            <p class="total">Total: <strong>${{ order.total.toFixed(2) }}</strong></p>
        </section>
    </main>
</template>

<style scoped>
    main {
        max-width: 480px;
        margin: 0 auto;
        padding: 1rem;
    }

    .error {
        color: #b00020;
    }

    .order {
        border: 1px solid #ddd;
        border-left: 6px solid #9e9e9e;
        border-radius: 8px;
        padding: 1rem 1.25rem;
    }

    .status-Received {
        border-left-color: #e65100;
    }

    .status-Preparing {
        border-left-color: #1565c0;
    }

    .status-Completed {
        border-left-color: #2e7d32;
    }

    .status-Cancelled {
        border-left-color: #9e9e9e;
    }

    .status-PendingPayment {
        border-left-color: #f9a825;
    }

    .where {
        margin: -0.5rem 0 1rem;
        color: #666;
        font-weight: 600;
    }

    .refund-box {
        padding: 0.75rem 1rem;
        margin-bottom: 1rem;
        background: #fff8e1;
        border-radius: 8px;
    }

        .refund-box.refunded {
            background: #e8f5e9;
        }

    .refund-title {
        margin: 0 0 0.25rem;
        font-weight: 700;
    }

    .muted {
        margin: 0;
        color: #666;
        font-size: 0.9rem;
    }

    .payment-box {
        padding: 0.75rem 1rem;
        margin-bottom: 1rem;
        background: #fff8e1;
        border-radius: 8px;
    }

    .pay-link {
        display: inline-block;
        padding: 0.6rem 1.2rem;
        background: #1565c0;
        color: #fff;
        border-radius: 8px;
        text-decoration: none;
        font-weight: 600;
    }

    .status-text {
        font-size: 1.4rem;
        font-weight: 700;
        margin: 0 0 1rem;
    }

    .steps {
        display: flex;
        gap: 0.5rem;
        list-style: none;
        padding: 0;
        margin: 0 0 1rem;
    }

        .steps li {
            flex: 1;
            padding: 0.5rem 0.25rem;
            text-align: center;
            font-size: 0.9rem;
            border-bottom: 4px solid #ddd;
            color: #888;
        }

            .steps li.done {
                border-bottom-color: #1565c0;
                color: #222;
            }

            .steps li.current {
                font-weight: 700;
            }

    .placed {
        color: #666;
        margin: 0 0 0.75rem;
    }

    .lines {
        padding-left: 1.2rem;
        margin: 0 0 0.75rem;
    }

    .total {
        font-size: 1.1rem;
        margin: 0;
    }
</style>