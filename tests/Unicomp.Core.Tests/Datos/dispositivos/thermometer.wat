;; SPDX-License-Identifier: GPL-3.0-only
;; Copyright (C) 2026 Dathinel
;;
;; This file is part of Unicomp, licensed under the GNU General Public
;; License version 3 only, with an additional permission under section 7
;; for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

(module
  (import "unicomp" "host_quantity" (func $quantity (param i32 i32) (result f64)))
  (memory (export "memory") 1 256)
  (data (i32.const 0) "T")
  (func (export "dev_i2c") (param $kind i32) (param $data i32) (param $t f64) (result i32)
    (local $index i32)
    (if (i32.eqz (local.get $kind))
      (then
        (if (i32.eqz (local.get $data)) (then (return (i32.const 1))))
        (i32.store (i32.const 16)
          (i32.trunc_f64_s (f64.mul (call $quantity (i32.const 0) (i32.const 1)) (f64.const 100))))
        (i32.store (i32.const 20) (i32.const 0))
        (return (i32.const 0))))
    (if (i32.eq (local.get $kind) (i32.const 2))
      (then
        (local.set $index (i32.load (i32.const 20)))
        (if (i32.ge_u (local.get $index) (i32.const 2)) (then (return (i32.const -1))))
        (i32.store (i32.const 20) (i32.add (local.get $index) (i32.const 1)))
        (return
          (i32.and
            (i32.shr_u (i32.load (i32.const 16)) (i32.mul (i32.sub (i32.const 1) (local.get $index)) (i32.const 8)))
            (i32.const 255)))))
    (if (i32.eq (local.get $kind) (i32.const 3)) (then (return (i32.const 0))))
    (i32.const 1)))
