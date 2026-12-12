<script setup="">
  import { ref } from 'vue'
  import { useRouter } from 'vue-router'
  import { useCustomerStore } from '../stores/customer'

  const customer = useCustomerStore()
  const router = useRouter()

  const displayName = ref('')
  const email = ref('')
  const password = ref('')
  const again = ref('')
  const busy = ref(false)
  const error = ref('')

  async function submit() {
  if (busy.value) return
  error.value = ''

  if (password.value !== again.value) {
  error.value = 'The passwords do not match.'
  return
  }

  busy.value = true
  try {
  await customer.register(email.value, password.value, displayName.value)
  router.push('/account')
  } catch (e) {
  error.value = e instanceof TypeError ? 'Could not reach the server.' : e.message
  } finally {
  busy.value = false
  }
  }
</script>

<template>
  <main class="acct">
    <div class="acct-narrow">
      <h1>Create an account</h1>

      <form class="acct-card acct-form" @submit.prevent="submit">
        <label class="acct-field">
          Your name
          <input v-model="displayName" maxlength="60" autocomplete="name" required="" />
        </label>
        <label class="acct-field">
          Email
          <input v-model="email" type="email" maxlength="254" autocomplete="email" required="" />
        </label>
        <label class="acct-field">
          Password
          <input v-model="password" type="password" autocomplete="new-password" required="" />
          <span class="acct-hint">At least 8 characters, with a letter and a number.</span>
        </label>
        <label class="acct-field">
          Repeat password
          <input v-model="again" type="password" autocomplete="new-password" required="" />
        </label>

        <p v-if="error" class="acct-notice acct-notice-error">{{ error }}</p>

        <button class="acct-btn acct-btn-primary" :disabled="busy">
          {{ busy ? 'Creating...' : 'Create account' }}
        </button>
      </form>

      <p>
        Already have an account? <RouterLink to="/account/login">Sign in</RouterLink>
      </p>
    </div>
  </main>
</template>