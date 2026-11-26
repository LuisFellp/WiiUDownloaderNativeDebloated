package main

import (
	"context"
	"log"
	"net"
	"net/http"
	"strings"
	"time"
)

const (
	FALLBACK_DNS_DIAL_TIMEOUT      = 10 * time.Second
	FALLBACK_DNS_RESOLVER_ENDPOINT = "1.1.1.1:53"
	HTTP_EXPECT_CONTINUE_TIMEOUT   = 1 * time.Second
	HTTP_IDLE_CONN_TIMEOUT         = 90 * time.Second
	HTTP_MAX_CONNS_PER_HOST        = 100
	HTTP_MAX_IDLE_CONNS            = 100
	HTTP_MAX_IDLE_CONNS_PER_HOST   = 100
	HTTP_RESPONSE_HEADER_TIMEOUT   = 10 * time.Second
	HTTP_TLS_HANDSHAKE_TIMEOUT     = 10 * time.Second
	NETWORK_DIAL_KEEP_ALIVE        = 30 * time.Second
	NETWORK_DIAL_TIMEOUT           = 30 * time.Second
)

func buildHTTPClient() *http.Client {
	return &http.Client{
		Transport: &http.Transport{
			Proxy: http.ProxyFromEnvironment,
			DialContext: func(ctx context.Context, network, addr string) (net.Conn, error) {
				dialer := &net.Dialer{Timeout: NETWORK_DIAL_TIMEOUT, KeepAlive: NETWORK_DIAL_KEEP_ALIVE}
				conn, err := dialer.DialContext(ctx, network, addr)
				if err == nil {
					return conn, nil
				}
				if !strings.Contains(err.Error(), "no such host") && !strings.Contains(err.Error(), "lookup") {
					return nil, err
				}
				log.Printf("DNS lookup failed for %s, retrying with 1.1.1.1...", addr)
				resolver := &net.Resolver{
					PreferGo: true,
					Dial: func(ctx context.Context, _, _ string) (net.Conn, error) {
						d := net.Dialer{Timeout: FALLBACK_DNS_DIAL_TIMEOUT}
						return d.DialContext(ctx, "udp", FALLBACK_DNS_RESOLVER_ENDPOINT)
					},
				}
				host, port, splitErr := net.SplitHostPort(addr)
				if splitErr != nil {
					return nil, err
				}
				ips, lookupErr := resolver.LookupIPAddr(ctx, host)
				if lookupErr != nil {
					log.Printf("fallback DNS lookup failed: %v", lookupErr)
					return nil, err
				}
				if len(ips) == 0 {
					return nil, err
				}
				targetAddr := net.JoinHostPort(ips[0].String(), port)
				return dialer.DialContext(ctx, network, targetAddr)
			},
			MaxIdleConns:          HTTP_MAX_IDLE_CONNS,
			MaxIdleConnsPerHost:   HTTP_MAX_IDLE_CONNS_PER_HOST,
			MaxConnsPerHost:       HTTP_MAX_CONNS_PER_HOST,
			IdleConnTimeout:       HTTP_IDLE_CONN_TIMEOUT,
			TLSHandshakeTimeout:   HTTP_TLS_HANDSHAKE_TIMEOUT,
			ResponseHeaderTimeout: HTTP_RESPONSE_HEADER_TIMEOUT,
			ExpectContinueTimeout: HTTP_EXPECT_CONTINUE_TIMEOUT,
		},
	}
}
