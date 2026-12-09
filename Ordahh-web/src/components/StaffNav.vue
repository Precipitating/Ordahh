<script setup>import { useRouter } from 'vue-router'
import { useAuthStore } from '../stores/auth'

const auth = useAuthStore()
const router = useRouter()

function logout() {
  auth.logout()
  router.push('/login')
}</script>

<template>
    <nav class="staff-nav">
        <RouterLink to="/staff">Orders</RouterLink>
        <RouterLink to="/staff/menu">Menu</RouterLink>
        <RouterLink to="/staff/sales">Sales</RouterLink>
        <RouterLink to="/staff/history">History</RouterLink>
        <RouterLink to="/staff/attention">Attention</RouterLink>
        <RouterLink to="/staff/reports">Reports</RouterLink>

        <button v-if="auth.isLoggedIn" class="logout" @click="logout">Log out</button>
    </nav>
</template>

<style scoped>
    .staff-nav {
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        gap: 0.75rem;
        margin-bottom: 1rem;
    }

        .staff-nav a {
            padding: 0.4rem 1rem;
            border: 1px solid #bbb;
            border-radius: 999px;
            color: #222;
            text-decoration: none;
        }

            .staff-nav a.router-link-exact-active {
                background: #1565c0;
                border-color: #1565c0;
                color: #fff;
            }

    .logout {
        margin-left: auto;
        padding: 0.4rem 1rem;
        font-size: 1rem;
        border: 1px solid #bbb;
        border-radius: 999px;
        background: #fff;
        cursor: pointer;
    }
</style>