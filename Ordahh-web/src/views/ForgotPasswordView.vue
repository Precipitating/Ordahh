<script setup="">
  import { ref } from 'vue'
  import { API_URL, readError } from '../api'

  const email = ref('')
  const busy = ref(false)
  const error = ref('')
  const sent = ref(false)

  async function submit() {
  if (busy.value) return
  busy.value = true
  error.value = ''

  try {
  const response = await fetch(`${API_URL}/api/account/forgot-password`, {
  method: 'POST',
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify({ email: email.value }),
  })
  if (response.status === 429) error.value = 'Too many requests. Try again in a minute.'
  else if (!response.ok) error.value = await readError(response, 'Something went wrong.')
  else sent.value = true
  } catch {
  error.value = 'Could not reach the server.'
  } finally {
  busy.value = false
  }
  }
</script>

<template>
  <main class="acct">
    <div class="acct-narrow">
      <h1>Forgot your password?</h1>

      <div v-if="sent" class="acct-card">
        <p>
          If an account exists for <strong>{{ email }}</strong>, we have sent a link to reset the password. It works for one hour.
        </p>
        <p class="acct-hint">Nothing arrived? Check your spam folder, or try again in a minute.</p>
      </div>

      <form v-else="" class="acct-card acct-form" @submit.prevent="submit">
        <p>Enter your email and we will send you a link to choose a new password.</p>
        <label class="acct-field">
          Email
          <input v-model="email" type="email" autocomplete="email" required="" />
        </label>

        <p v-if="error" class="acct-notice acct-notice-error">{{ error }}</p>

        <button class="acct-btn acct-btn-primary" :disabled="busy">
          {{ busy ? 'Sending...' : 'Send reset link' }}
        </button>
      </form>

      <p>
        <RouterLink to="/account/login">Back to sign in</RouterLink>
      </p>
    </div>
  </main>
</template>