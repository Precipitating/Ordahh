<script setup="">
  import { ref } from 'vue'
  import { useRoute, useRouter } from 'vue-router'
  import { useCustomerStore } from '../stores/customer'

  const customer = useCustomerStore()
  const route = useRoute()
  const router = useRouter()

  const email = ref('')
  const password = ref('')
  const busy = ref(false)
  const error = ref('')
  const justReset = route.query.reset === '1'

  // only ever go to a page on this site
  function destination() {
  const wanted = route.query.redirect
  return typeof wanted === 'string' && wanted.startsWith('/') && !wanted.startsWith('//')
  ? wanted
  : '/account/orders'
  }

  async function submit() {
  if (busy.value) return
  busy.value = true
  error.value = ''

  try {
  await customer.login(email.value, password.value)
  router.push(destination())
  } catch (e) {
  error.value = e instanceof TypeError ? 'Could not reach the server.' : e.message
  password.value = ''
  } finally {
  busy.value = false
  }
  }
</script>

<template>
  <main class="acct">
    <div class="acct-narrow">
      <h1>Sign in</h1>
      <p v-if="justReset" class="acct-notice acct-notice-success">Password changed. Sign in with the new one.</p>

      <form class="acct-card acct-form" @submit.prevent="submit">
        <label class="acct-field">
          Email
          <input v-model="email" type="email" autocomplete="email" required="" />
        </label>
        <label class="acct-field">
          Password
          <input v-model="password" type="password" autocomplete="current-password" required="" />
        </label>

        <p v-if="error" class="acct-notice acct-notice-error">{{ error }}</p>

        <button class="acct-btn acct-btn-primary" :disabled="busy">
          {{ busy ? 'Signing in...' : 'Sign in' }}
        </button>
        <RouterLink to="/account/forgot-password">Forgot your password?</RouterLink>
      </form>

      <p>
        New here? <RouterLink to="/account/register">Create an account</RouterLink>
      </p>
      <p>
        <RouterLink to="/">Back to the menu</RouterLink>
      </p>
    </div>
  </main>
</template>