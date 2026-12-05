(set-logic ALL)
(declare-const same-document Bool)
(declare-const same-page Bool)
(declare-const same-selection Bool)
(declare-const same-colors Bool)
(declare-const active Bool)
(declare-const request-generation Int)
(declare-const live-generation Int)
(declare-const valid-color Bool)
(declare-const outline-target Bool)
(declare-const selected-object Bool)
(declare-const fill (_ BitVec 32))
(declare-const outline (_ BitVec 32))
(declare-const rgb (_ BitVec 32))

(define-fun matching-target () Bool
  (and same-document same-page same-selection same-colors))
(define-fun can-apply () Bool
  (and active matching-target (= request-generation live-generation) valid-color))
(define-fun with-rgb ((old (_ BitVec 32))) (_ BitVec 32)
  (bvor (bvand old #xff000000) (bvand rgb #x00ffffff)))
(define-fun next-fill () (_ BitVec 32)
  (ite (and can-apply selected-object (not outline-target)) (with-rgb fill) fill))
(define-fun next-outline () (_ BitVec 32)
  (ite (and can-apply selected-object outline-target) (with-rgb outline) outline))

; A canceled request or an older generation cannot change any color.
(push)
(assert (or (not active) (not (= request-generation live-generation))))
(assert (or (not (= fill next-fill)) (not (= outline next-outline))))
(check-sat)
(pop)

; Only the selected field on selected objects can change.
(push)
(assert (or (and (or (not selected-object) outline-target) (not (= fill next-fill)))
            (and (or (not selected-object) (not outline-target)) (not (= outline next-outline)))))
(check-sat)
(pop)

; Choosing RGB preserves the existing alpha of both fields.
(push)
(assert (or (not (= (bvand fill #xff000000) (bvand next-fill #xff000000)))
            (not (= (bvand outline #xff000000) (bvand next-outline #xff000000)))))
(check-sat)
(pop)

; IDs and values alone cannot distinguish a request issued before leaving and returning.
(push)
(assert matching-target)
(assert active)
(assert valid-color)
(assert (< request-generation live-generation))
(assert (not can-apply))
(check-sat)
(pop)
