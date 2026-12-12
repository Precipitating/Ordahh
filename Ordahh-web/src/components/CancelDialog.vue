<script setup>
import { useRouter } from 'vue-router'
import { useCustomerStore } from '../stores/customer'

const customer = useCustomerStore()
const router = useRouter()

function signOut() {
        customer.logout()
        router.push('/')
}
</script>

<template>
    <nav class="acct-nav">
        <RouterLink to="/">Menu</RouterLink>
        <RouterLink to="/account/orders">My orders</RouterLink>
        <RouterLink to="/account">Account</RouterLink>
        <button class="acct-push" @click="signOut">Sign out</button>
    </nav>
</template>