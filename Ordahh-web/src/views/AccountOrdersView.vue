<script setup="">
  import { ref, computed, watch, onMounted, onUnmounted } from 'vue'
  import { useCustomerApi } from '../composables/useCustomerApi'
  import { readError } from '../api'
  import AccountNav from '../components/AccountNav.vue'
  import StatusBadge from '../components/StatusBadge.vue'

  const PAGE_SIZE = 10
  const { customerFetch } = useCustomerApi()

  const scope = ref('active')   // active | past
  const page = ref(1)
  const data = ref({ items: [], total: 0 })
  const loading = ref(true)
  const error = ref('')
  let timer

  const pageCount = computed(() => Math.max(1, Math.ceil(data.value.total / PAGE_SIZE)))

  async function load(quiet = false) {
  if (!quiet) loading.value = true
  try {
  const response = await customerFetch(
  `/api/account/orders?scope=${scope.value}&page=${page.value}&pageSize=${PAGE_SIZE}`)
  if (!response.ok) throw new Error(await readError(response, 'Could not load your orders.'))
  data.value = await response.json()
  error.value = ''
  } catch (e) {
  if (e.name !== 'SessionExpiredError')
  error.value = e instanceof TypeError ? 'Could not reach the server.' : e.message
  } finally {
  loading.value = false
  }
  }

  function setScope(value) {
  scope.value = value
  page.value = 1
  }

  watch([scope, page], () => load())

  onMounted(() => {
  load()
  // active orders change as the kitchen works on them
  timer = setInterval(() => {
  if (scope.value === 'active' && !document.hidden) load(true)
  }, 15000)
  })
  onUnmounted(() => clearInterval(timer))

  const money = (n) => `$${n.toFixed(2)}`
  const when = (iso) => new Date(iso).toLocaleString(undefined, {
  month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit',
  })
</script>

<template>
  <main class="acct">
    <AccountNav />
    <h1>My orders</h1>

    <div class="acct-tabs" role="tablist">
      <button :class="{ on: scope === 'active' }" @click="setScope('active')">In progress</button>
      <button :class="{ on: scope === 'past' }" @click="setScope('past')">History</button>
    </div>

    <p v-if="error" class="acct-notice acct-notice-error">{{ error }}</p>
    <p v-else-if="loading">Loading...</p>
    <div v-else-if="data.items.length === 0" class="acct-card">
      <p v-if="scope === 'active'">You have no orders in progress.</p>
      <p v-else="">No past orders yet.</p>
      <RouterLink to="/">Browse the menu</RouterLink>
    </div>

    <template v-else="">
      <article v-for="o in data.items" :key="o.trackingCode" class="acct-card">
        <div class="acct-spread">
          <strong>{{ when(o.createdAt) }}</strong>
          <StatusBadge :status="o.status" />
        </div>
        <p class="acct-hint">
          {{ o.orderType === 'DineIn' ? `Dine in, table ${o.tableLabel}` : 'Takeaway' }}
        </p>

        <ul class="acct-lines">
          <li v-for="l in o.items" :key="l.menuItemId">
            <span>
              {{ l.quantity }} &times; {{ l.name }}
              <span v-if="l.discountName" class="badge badge-accent">{{ l.discountName }}</span>
            </span>
            <span>{{ money(l.unitPrice * l.quantity) }}</span>
          </li>
        </ul>

        <div class="acct-spread">
          <strong>Total {{ money(o.total) }}</strong>
          <span v-if="o.refundState" class="badge badge-info">{{ o.refundState }}</span>
        </div>

        <div class="acct-row" style="margin-top:0.75rem">
          <RouterLink class="acct-btn" :to="`/track/${o.trackingCode}`">Track order</RouterLink>
          <a v-if="o.paymentUrl" class="acct-btn acct-btn-primary"
             :href="o.paymentUrl" target="_blank" rel="noopener">Pay now</a>
        </div>
      </article>

      <div v-if="pageCount > 1" class="acct-row">
        <button class="acct-btn" :disabled="page <= 1" @click="page--">Newer
        </button>
        <span class="acct-hint">Page {{ page }} of {{ pageCount }}</span>
        <button class="acct-btn" :disabled="page >= pageCount" @click="page++">Older</button>
      </div>
    </template>
  </main>
</template>