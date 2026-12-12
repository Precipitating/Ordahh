<script setup>
import { ref, onMounted } from 'vue'
import { useRoute } from 'vue-router'
import { API_URL, readError } from '../api'
import { useCustomerStore } from '../stores/customer'

const route = useRoute()
const customer = useCustomerStore()

const isChange = route.meta.kind === 'change'
const state = ref('working')   // working | done | error
const message = ref('')

onMounted(async () => {
        const token = typeof route.query.token === 'string' ? route.query.token : ''
        if (!token) {
            state.value = 'error'
            message.value = 'This link is incomplete.'
            return
        }

        try {
            const response = await fetch(
                `${API_URL}/api/account/${isChange ? 'confirm-email-change' : 'verify-email'}`,
                {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ token }),
                })

            if (!response.ok) {
                state.value = 'error'
                message.value = await readError(response, 'This link is invalid or has expired.')
                return
            }

            message.value = (await response.json()).message
            state.value = 'done'
            await customer.refreshProfile()   // clears the "not verified" banner if signed in
        } catch {
            state.value = 'error'
            message.value = 'Could not reach the server.'
        }
})
</script>

<template>
    <main class="acct">
        <div class="acct-narrow">
            <h1>{{ isChange ? 'Confirm new email' : 'Confirm email' }}</h1>

            <div class="acct-card">
                <p v-if="state === 'working'">Checking your link...</p>
                <p v-else-if="state === 'done'" class="acct-notice acct-notice-success">{{ message }}</p>
                <p v-else class="acct-notice acct-notice-error">{{ message }}</p>

                <RouterLink v-if="state !== 'working'"
                            :to="customer.isLoggedIn ? '/account' : '/account/login'">
                    {{ customer.isLoggedIn ? 'Go to your account' : 'Sign in' }}
                </RouterLink>
            </div>
        </div>
    </main>
</template>